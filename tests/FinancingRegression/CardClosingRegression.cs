using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
internal static class CardClosingRegression
{
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
    public static async Task RunAsync()
    {
        var card = new Account { ID = 12, Name = "VISA", Currency = "ARS", ClosingDay = 29, DueDay = 11,
            CreditCardFinancingAnnualRate = 77.9m, CreditCardFinancingVatRate = 21, CreditCardStampTaxRate = 1.2m };
        var prior = new FixedExpense { Amount = 5838822.68m, FinancingInterest = 296775.46m,
            PaymentYearMonth = "2026-10", StatementDueDate = new(2026,10,9) };
        var next = new FixedExpense { Amount = 8788177.14m, StatementPurchases = 2277782.51m,
            FinancedPrincipal = 5939854.10m, FinancingInterest = 385399.08m, FinancingVat = 80933.81m,
            FinancingStampTax = 104207.64m, PesifiedUsdPrincipal = 101031.42m, PesifiedUsdInterest = 6900.03m,
            PesifiedUsdVat = 1449.01m, PesifiedUsdStampTax = 1312.57m,
            Currency = "ARS", PaymentYearMonth = "2026-11", StatementDueDate = new(2026,11,10),
            UsdPesificationDetails = JsonSerializer.Serialize(new[] { new CreditCardUsdPesificationHelper.Conversion(
                57, new(2026,10,9), 65.49m, 1542.7m, 101031.42m, 6900.03m, 1449.01m, 1312.57m) }) };
        CreditCardClosingHelper.Consolidate(card, next, new(2026,10,29), new(2026,11,11), 2815891.07m,
            prior, new[] { (new DateTime(2026,10,9),809630m) }, 0);
        Check(next.Amount == 9347490.78m && next.StatementPurchases == 2815891.07m,
            "November closing replaces old purchases and includes 2.8m once with financed debt and charges");
        Check(next.FinancingInterest == 397442.80m && next.FinancingVat == 83462.99m && next.FinancingStampTax == 110839.82m,
            "Closing recalculates 33 days to November 11 including USD financing without changing its maturity quote");
        Check(next.StatementClosingDate == new DateTime(2026,10,29) && next.StatementDueDate == new DateTime(2026,11,11)
            && next.StatementConsolidationDetails!.Contains("2277782.51"), "Consolidated closing and prior composition are auditable");
        var detail = CreditCardStatementDetailHelper.Build(card, next, 0);
        Check(detail.CompositionDifference == 0 && detail.UsdConversions.Single().ExchangeRate == 1542.7m,
            "Consolidated composition reconciles to the cent and keeps historical MEP");
        CreditCardClosingHelper.Consolidate(card, next, new(2026,10,29), new(2026,11,11), 99999999, prior, [], 0);
        Check(next.Amount == 9347490.78m, "Subsequent refreshes cannot add or replace purchases in a consolidated closing");
        card.TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeClosingDate;
        var plans = CreditCardProjectionHelper.GetPlannedPaymentsArs(card, next, new(2026,11,1), new(2026,10,30), null, 1500);
        Check(plans.Count == 1 && plans[0].Date == new DateTime(2026,11,11) && plans[0].Amount == next.Amount,
            "A closed statement is payable November 11 instead of the next closing date");

        if (DateTime.Today.Day <= 1) return;
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), x => x.EnableNullChecks(false)).Options);
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var ars = new Account { ID = 1, UserID = 4, Name = "Test ARS", Currency = "ARS", Type = AccountType.TarjetaCredito,
            ClosingDay = 1, DueDay = 11, DueMonthOffset = 1, MinimumPaymentPercentage = 10m };
        var usd = new Account { ID = 2, UserID = 4, Name = "Test USD", Currency = "USD", Type = AccountType.TarjetaCredito,
            ClosingDay = 2, DueDay = 10, DueMonthOffset = 1 };
        var pending = new FixedExpense { ID = 1, UserID = 4, AccountID = 3, CategoryID = 1, CreditCardAccountID = 1,
            Active = true, Currency = "ARS", Amount = 10000, StatementPurchases = 10000,
            PaymentYearMonth = month.AddMonths(1).ToString("yyyy-MM"), StatementDueDate = month.AddMonths(1).AddDays(9) };
        db.AddRange(ars, usd, pending, new Account { ID = 3, UserID = 4, Type = AccountType.Banco },
            new Category { ID = 1, Name = "Tarjeta de crédito", Type = "Gasto" },
            new CreditCardTransaction { ID = 1, Account = ars, Amount = 70000, TransactionDate = month },
            new CreditCardTransaction { ID = 2, Account = ars, Amount = 99999, TransactionDate = month.AddDays(1) });
        await db.SaveChangesAsync(default);
        var sync = new SyncCreditCardFixedExpensesHandler(db, new Quotes());
        await sync.Handle(new(4, month.Year, month.Month), default);
        Check(pending.StatementPurchases == 70000 && pending.StatementDueDate == month.AddMonths(1).AddDays(10),
            "Sync repairs an early snapshot using cycle purchases and excludes purchases after closing");
        Check(pending.StatementMinimumPayment == 7084m && pending.StatementMinimumEstimatedPercentage == 10m
            && await db.Transaction.CountAsync() == 0,
            "Closing sync captures the estimated minimum without creating a payment or debit");
        Check(usd.ClosingDay == 1 && usd.DueDay == 11, "Same physical card closes and matures together in ARS and USD");
        db.CreditCardTransaction.RemoveRange(db.CreditCardTransaction); await db.SaveChangesAsync(default);
        await sync.Handle(new(4, month.Year, month.Month), default);
        Check(pending.StatementPurchases == 70000 && pending.StatementMinimumPayment == 7084m, "Sync preserves a consolidated closing after editable transactions change");
    }
    private sealed class Quotes : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarTarjetaAsync() => throw new Exception("MEP only");
    }
}
