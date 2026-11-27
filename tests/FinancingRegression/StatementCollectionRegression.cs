using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Features.Persons.Queries;
using SistemaGastos.Application.Features.Persons.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class StatementCollectionRegression
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
    private static async Task Seed(ApplicationDbContext db)
    {
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var card = new Account { ID = 12, UserID = 4, Name = "VISA", Currency = "ARS", Type = AccountType.TarjetaCredito, ClosingDay = 29, DueMonthOffset = 1 };
        db.AddRange(card, new Account { ID = 1, UserID = 4, Name = "Banco", Currency = "ARS", Type = AccountType.Banco },
            new Person { ID = 3, UserID = 4, Name = "Andres", CollectionDay = 1, CollectedMonths = month.ToString("yyyy-MM") },
            new Category { ID = 1, Name = "Tarjeta de crédito", Type = "Gasto" }, new Category { ID = 2, Name = "Cobros", Type = "Ingreso" },
            new CreditCardTransaction { ID = 691, Account = card, CategoryID = 1, Description = "Publicidad AL", Amount = 39850.78m,
                TransactionDate = month.AddMonths(-5).AddDays(4), ActualInstallment = 6, Installments = 6,
                SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 3, Percentage = 100 } } },
            new CreditCardTransaction { ID = 797, Account = card, CategoryID = 1, Description = "CERAMERICALAT", Amount = 17149.30m,
                TransactionDate = month.AddMonths(-3).AddDays(2), ActualInstallment = 4, Installments = 9,
                SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 3, Percentage = 100 } } },
            new CreditCardTransaction { ID = 951, Account = card, CategoryID = 1, Description = "CASTELAR", Amount = 93895.81m,
                TransactionDate = month.AddMonths(-1).AddDays(23), ActualInstallment = 2, Installments = 6,
                SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 3, Percentage = 33.33m } } },
            new Transaction { ID = 1, AccountID = 1, CategoryID = 2, PersonID = 3, Description = "Cobro: Andres", Amount = 57000.08m, Date = month.AddHours(15) },
            new FixedIncome { ID = 22, UserID = 4, PersonID = 3, AccountID = 1, CategoryID = 2, Name = "Cuenta de Andres", Amount = 57000.08m,
                CollectionYearMonth = month.ToString("yyyy-MM"), StartDate = month, Active = true, ReceiptDay = 1 });
        await db.SaveChangesAsync(default);
    }
    public static async Task RunAsync()
    {
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); var next = month.AddMonths(1);
        await using var db = Db(); await Seed(db);
        var query = new GetPersonAccountsHandler(db, new Dolar());
        var statement = (await query.Handle(new(4, month.Year, month.Month), default)).Single();
        Check(statement.NetOwed == 88295.55m && statement.Items.Count == 3 && statement.Items.Any(i => i.TransactionID == 691),
            "Andres current statement includes 6/6 despite prior statement collected this month: 88295.55 total");
        Check(statement.CollectionYearMonth == next.ToString("yyyy-MM") && !statement.IsCollectedThisMonth,
            "Current statement explicitly belongs to next month's collection cycle");
        var off = (await query.Handle(new(4, month.Year, month.Month, false), default)).Single();
        Check(off.NetOwed == 48444.77m, "Final installment switch changes only 39850.78 while preserving other Andres charges");
        Check((await query.Handle(new(4, month.Year, month.Month, ReferenceIsCollectionMonth: true), default)).Single().NetOwed == 0,
            "Current collection month remains settled as the prior statement");
        Check((await query.Handle(new(4, next.Year, next.Month, ReferenceIsCollectionMonth: true), default)).Single().NetOwed == 88295.55m,
            "Next collection month contains current statement including last installment");
        var daily = new GetDailyBalancesHandler(db, new Dolar(), new NoAccrual());
        var calendar = await daily.Handle(new(4, next.Year, next.Month, 1), default);
        Check(calendar.Days.SelectMany(d => d.Items).Where(i => i.SourceType == "Personas").Sum(i => i.Amount) == 88295.55m,
            "Daily projection forecasts Andres collection next month, not in statement month");
        var monthly = await new GetProjectedBalancesHandler(db, new Dolar()).Handle(new(4), default);
        Check(monthly.Single(m => m.Year == next.Year && m.Month == next.Month).PersonsReceivable == 88295.55m,
            "Monthly projection agrees with next month's complete person collection");
        var pay = new RegisterPersonPaymentHandler(db, new Dolar());
        Check(await pay.Handle(new(3, 4, 1, 1000, CollectionYearMonth: next.ToString("yyyy-MM")), default),
            "Advance partial receipt accepts explicit collection period");
        var after = (await query.Handle(new(4, month.Year, month.Month), default)).Single();
        Check(after.NetOwed == 87295.55m && db.FixedIncome.Single(f => f.CollectionYearMonth == next.ToString("yyyy-MM")).StatementYearMonth == month.ToString("yyyy-MM"),
            "Advance partial receipt freezes correct statement and leaves remaining amount payable");
        Check(db.Transaction.Single(t => t.ID != 1).PersonCollectionYearMonth == next.ToString("yyyy-MM")
            && !db.Person.Single().CollectedMonths!.Split(',').Contains(next.ToString("yyyy-MM")),
            "Partial receipt records its period without marking whole next cycle collected");
        Check(await pay.Handle(new(3, 4, 1, 87295.55m, CollectionYearMonth: next.ToString("yyyy-MM")), default)
            && (await query.Handle(new(4, month.Year, month.Month), default)).Single().NetOwed == 0,
            "Completing advance receipt settles only its explicit statement");
        Check((await query.Handle(new(4, next.Year, next.Month), default)).Single().NetOwed == 48444.77m,
            "Collecting current statement early does not erase next statement's installments");
        Check(db.FixedIncome.Single(f => f.ID == 22).Amount == 57000.08m && db.Transaction.Single(t => t.ID == 1).Amount == 57000.08m,
            "Historical closing and actual prior payment amounts remain unchanged");

        await using var individual = Db(); await Seed(individual);
        var individualPay = new RegisterPersonPaymentHandler(individual, new Dolar());
        Check(await individualPay.Handle(new(3, 4, 1, 39850.78m, 691, next.ToString("yyyy-MM")), default),
            "Individual last-installment receipt records correct future collection period");
        var individualView = new GetPersonAccountsHandler(individual, new Dolar());
        Check((await individualView.Handle(new(4, month.Year, month.Month), default)).Single().NetOwed == 48444.77m
            && individual.CreditCardTransactionCobro.Single().CollectionYearMonth == next.ToString("yyyy-MM"),
            "Individual advance receipt excludes only selected current installment");

        await using var closing = Db(); await Seed(closing);
        closing.Account.Single(a => a.ID == 12).ClosingDay = 1; await closing.SaveChangesAsync(default);
        if (DateTime.Today.Day > 1)
        {
            await new SyncCreditCardFixedExpensesHandler(closing, new Dolar()).Handle(new(4, month.Year, month.Month), default);
            var snapshot = closing.FixedIncome.Single(f => f.CollectionYearMonth == next.ToString("yyyy-MM"));
            Check(snapshot.Amount == 88295.55m && snapshot.StatementYearMonth == month.ToString("yyyy-MM"),
                "Closing next month's receivable captures current statement's final installment instead of projecting 7/6");
        }
    }
    private sealed class Dolar : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) => GetDolarBolsaAsync();
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(1500m);
    }
    private sealed class NoAccrual : IAccountInterestService
    {
        public Task RunAccrualAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RecalculateAsync(int id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int id, CancellationToken ct = default) => Task.FromResult(0m);
    }
}
