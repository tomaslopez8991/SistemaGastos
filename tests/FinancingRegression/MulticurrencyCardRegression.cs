using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Accounts.Commands;
using SistemaGastos.Application.Features.Accounts.Handlers;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class MulticurrencyCardRegression
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    public static async Task RunAsync()
    {
        var ars = new Account { ID = 1, Name = "Visa ARS", CreditCardGroupName = "Visa 1234", UserID = 4,
            Currency = "ARS", Type = AccountType.TarjetaCredito, Balance = -10000 };
        var usd = new Account { ID = 2, Name = "Visa USD", CreditCardGroupName = "Visa 1234", UserID = 4,
            Currency = "USD", Type = AccountType.TarjetaCredito, Balance = -100 };
        DailyBalanceItemDto Row(int id, decimal amount, long statement, int day = 10, int funding = 10) => new()
        { TcAccountId = id, SourceId = statement, SourceType = "GastoFijo", Amount = amount,
            TcTotalAmount = amount, Day = day, FundingAccountId = funding };
        var rows = new[] { Row(1, 10000, 1), Row(2, 150000, 2) };
        var grouped = CreditCardCalendarGroupHelper.Group(rows, new[] { ars, usd }, 1500m);
        Check(grouped.Count == 1 && grouped[0].Amount == 160000 && grouped[0].TcTotalAmount == 160000,
            "One card combines ARS and USD at raw MEP without card tax surcharge");
        Check(grouped[0].TcComponents.Single(x => x.TcCurrency == "USD").TcNativeTotalAmount == 100,
            "Currency breakdown retains original USD and original statement IDs");
        Check(rows.Sum(x => x.Amount) == grouped.Sum(x => x.Amount), "Grouping does not duplicate projected cashflow");
        Check(CreditCardCalendarGroupHelper.Group(new[] { Row(1, 10000, 1), Row(2, 150000, 2, 11) },
            new[] { ars, usd }, 1500).Count == 2, "Different payment dates remain distinct");
        Check(CreditCardCalendarGroupHelper.Group(new[] { Row(1, 10000, 1), Row(2, 150000, 2, funding: 11) },
            new[] { ars, usd }, 1500).Count == 2, "Different funding accounts retain correct daily cashflow");
        var different = new Account { ID = 3, Name = "Amex USD", CreditCardGroupName = "Amex", UserID = 4, Currency = "USD" };
        Check(CreditCardCalendarGroupHelper.Group(new[] { Row(1, 10000, 1), Row(3, 150000, 3) },
            new[] { ars, different }, 1500).Count == 2, "Distinct cards never merge by currency alone");

        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var source = new Account { ID = 10, UserID = 4, Name = "Banco", Currency = "ARS", Type = AccountType.Banco, Balance = 200000 };
        var period = DateTime.Today.ToString("yyyy-MM");
        var peso = new FixedExpense { ID = 1, UserID = 4, CreditCardAccountID = 1, Amount = 10000,
            Currency = "ARS", Active = true, Name = "Visa ARS", PaymentYearMonth = period, CategoryID = 1 };
        var dollar = new FixedExpense { ID = 2, UserID = 4, CreditCardAccountID = 2, Amount = 100,
            Currency = "USD", Active = true, Name = "Visa USD", PaymentYearMonth = period, CategoryID = 1 };
        db.AddRange(ars, usd, source, peso, dollar, new Category { ID = 1, Type = "Gasto", Name = "Tarjeta" });
        await db.SaveChangesAsync(default);
        var rescheduler = new RescheduleProjectionItemHandler(db);
        await rescheduler.Handle(new(4, "TarjetaCredito", 1, DateTime.Today.Year, DateTime.Today.Month, 10, 12,
            false, ApplyToGroup: true), default);
        Check(await db.ProjectionScheduleOverride.CountAsync(x => x.TargetDay == 12) == 2,
            "Dragging one grouped payment reschedules both currency legs in one operation");
        var planner = new SetCreditCardProjectionScenarioHandler(db);
        await planner.Handle(new(4, 1, DateTime.Today.Year, DateTime.Today.Month, TcProjectionMode.Minimo, null,
            TcDistributionStrategy.LumpSumBeforeDueDate, ApplyToGroup: true), default);
        Check(await db.CreditCardProjectionScenario.CountAsync(x => x.Mode == TcProjectionMode.Minimo) == 2,
            "One scenario action updates both currencies atomically");
        Check(!await planner.Handle(new(4, 1, DateTime.Today.Year, DateTime.Today.Month, TcProjectionMode.Personalizado, 1000,
            TcDistributionStrategy.Daily, ApplyToGroup: true), default),
            "A custom ARS target is never duplicated across the two currencies");
        var handler = new PayCreditCardHandler(db, new Mep());
        try
        {
            await handler.Handle(new(1, 10, 160000m, DateTime.Today, 4, FixedExpenseIds: new[] { 1, 2 }, MepRate: 1499m), default);
            throw new Exception("Stale MEP quote was accepted");
        }
        catch (ArgumentException) { }
        Check(peso.Amount == 10000 && dollar.Amount == 100 && source.Balance == 200000,
            "A stale MEP quote cannot silently change the authorized payment");
        await handler.Handle(new(1, 10, 25000m, DateTime.Today, 4, FixedExpenseIds: new[] { 1, 2 }, MepRate: 1500m), default);
        Check(peso.Amount == 0 && dollar.Amount == 90 && source.Balance == 175000
            && ars.Balance == 0 && usd.Balance == -90,
            "Unified partial payment debits ARS once and applies ARS first then native USD");
        Check(await db.Transaction.CountAsync() == 2 && await db.Transaction.SumAsync(x => x.Amount) == 25000,
            "Unified payment preserves per-statement receipt links without duplicate debit");
        try
        {
            await handler.Handle(new(2, 10, 200000m, DateTime.Today, 4, FixedExpenseIds: new[] { 2 }, MepRate: 1500m), default);
            throw new Exception("Overpayment was accepted");
        }
        catch (ArgumentException) { }
        Check(dollar.Amount == 90 && source.Balance == 175000 && await db.Transaction.CountAsync() == 2,
            "Invalid grouped payment leaves every balance and receipt unchanged");
        await handler.Handle(new(2, 10, 135000m, DateTime.Today, 4, FixedExpenseIds: new[] { 2 }, MepRate: 1500m), default);
        Check(dollar.Amount == 0 && usd.Balance == 0 && source.Balance == 40000,
            "Final grouped payment clears USD and cannot finance it again");
        var foreign = new FixedExpense { ID = 3, UserID = 5, CreditCardAccountID = 2, Amount = 1,
            Active = true, Currency = "USD", PaymentYearMonth = period };
        db.Add(foreign); await db.SaveChangesAsync(default);
        try
        {
            await handler.Handle(new(2, 10, 1500m, DateTime.Today, 4, FixedExpenseIds: new[] { 3 }), default);
            throw new Exception("Foreign statement was accepted");
        }
        catch (ArgumentException) { }
        Check(foreign.Amount == 1 && source.Balance == 40000, "Grouped payment enforces statement ownership");
    }
    private sealed class Mep : IDolarService
    {
        public Task<decimal> GetDolarTarjetaAsync() => throw new Exception("Card tax quote must never be used for MEP conversion");
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) => Task.FromResult(1500m);
    }
}
