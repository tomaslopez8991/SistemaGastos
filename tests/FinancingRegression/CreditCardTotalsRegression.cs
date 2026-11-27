using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Transactions.Handlers;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class CreditCardTotalsRegression
{
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var next = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1).ToString("yyyy-MM");
        var ars = new Account { ID = 1, UserID = 4, Currency = "ARS", Type = AccountType.TarjetaCredito, DueMonthOffset = 1 };
        var usd = new Account { ID = 2, UserID = 4, Currency = "USD", Type = AccountType.TarjetaCredito, DueMonthOffset = 1 };
        var other = new Account { ID = 3, UserID = 5, Currency = "ARS", Type = AccountType.TarjetaCredito, DueMonthOffset = 1 };
        var unclosed = new Account { ID = 4, UserID = 4, Currency = "ARS", Type = AccountType.TarjetaCredito, DueMonthOffset = 1 };
        db.AddRange(ars, usd, other, unclosed,
            new CreditCardTransaction { ID = 1, Account = ars, Amount = 2571239.19m, Fixed = true },
            new CreditCardTransaction { ID = 2, Account = usd, Amount = 55.29m, Fixed = true },
            new CreditCardTransaction { ID = 3, Account = ars, Amount = 6793.49m, Fixed = true, Description = "Spotify" },
            new CreditCardTransaction { ID = 4, Account = other, Amount = 99999999m, Fixed = true },
            new CreditCardTransaction { ID = 5, Account = unclosed, Amount = 100m },
            new FixedExpense { ID = 1, UserID = 4, CreditCardAccountID = 1, Currency = "ARS", Amount = 8677484.11m, StatementPurchases = 2277782.51m, PaymentYearMonth = next },
            new FixedExpense { ID = 2, UserID = 4, CreditCardAccountID = 2, Currency = "USD", Amount = 117.80m, StatementPurchases = 52.31m, PaymentYearMonth = next },
            new FixedExpense { ID = 3, UserID = 4, CreditCardAccountID = 1, Currency = "ARS", Amount = 5838822.68m, PaymentYearMonth = DateTime.Today.ToString("yyyy-MM"), RolledOverDate = DateTime.Today });
        await db.SaveChangesAsync(default);
        var handler = new GetCreditCardTotalsHandler(db);
        var totals = await handler.Handle(new(4), default);
        if (totals.TotalArs != 8677584.11m || totals.TotalUsd != 117.80m)
            throw new Exception("Header must use pending composed statements without duplicate purchases or rolled principal");
        Console.WriteLine("PASS Card totals preserve ARS/USD statements, exclude other users and include unclosed purchases");
        if (totals.FixedArs != 2578032.68m || totals.FixedUsd != 55.29m || totals.VariableArs != 100m)
            throw new Exception("Composition must keep Spotify in pesos and USD purchases in dollars");
        Console.WriteLine("PASS Consumption composition keeps Spotify pesos separate from dollar totals");
        var detail = totals.StatementDetails.Single(x => x.AccountId == 1);
        if (detail.Purchases != 2277782.51m || detail.CurrentModulePurchases != 2578032.68m
            || totals.StatementDetails.Any(x => x.AccountId == 3))
            throw new Exception("Header detail must retain captured/live purchases and exclude other users");
        Console.WriteLine("PASS Header exposes captured versus editable purchases for the authenticated user's statements");
        (await db.FixedExpense.SingleAsync(f => f.ID == 1)).Amount -= 1000m;
        await db.SaveChangesAsync(default);
        if ((await handler.Handle(new(4), default)).TotalArs != 8676584.11m)
            throw new Exception("A partial payment must reduce pending amounts without re-adding purchases");
        Console.WriteLine("PASS Card header respects partial payments instead of reverting to raw purchase totals");
    }
}
