using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Features.Persons.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class FinalPersonInstallmentRegression
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var person = new Person { ID = 1, UserID = 1, Name = "Persona", DiscountAmount = 10 };
        var card = new Account { ID = 1, UserID = 1, Name = "TC", Currency = "ARS", Type = AccountType.TarjetaCredito, ClosingDay = 31, DueMonthOffset = 0 };
        var bank = new Account { ID = 2, UserID = 1, Name = "Banco", Currency = "ARS", Type = AccountType.Banco };
        var usd = new Account { ID = 3, UserID = 1, Name = "USD", Currency = "USD", Type = AccountType.TarjetaCredito, ClosingDay = 31, DueMonthOffset = 0 };
        var final = new CreditCardTransaction { ID = 1, Account = card, Amount = 100, Description = "Última", CategoryID = 1,
            TransactionDate = month.AddMonths(-5), ActualInstallment = 6, Installments = 6,
            SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 1, Percentage = 50 } } };
        var continuing = new CreditCardTransaction { ID = 2, Account = card, Amount = 60, Description = "Continúa", CategoryID = 1,
            TransactionDate = month.AddMonths(-3), ActualInstallment = 3, Installments = 6,
            SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 1, Percentage = 100 } } };
        db.AddRange(person, card, bank, usd, new Category { ID = 1, Type = "Gasto", Name = "Gasto" },
            new Category { ID = 2, Type = "Ingreso", Name = "Cobro" }, final, continuing,
            new Transaction { ID = 1, AccountID = 2, CategoryID = 1, PersonID = 1, PersonPercentage = 50,
                Date = month, Amount = 20, Description = "Otro gasto" },
            new FixedExpense { ID = 1, UserID = 1, AccountID = 2, CategoryID = 1, PersonID = 1,
                Name = "Internet", Amount = 30, Active = true, StartDate = month, PaymentDay = 10 });
        await db.SaveChangesAsync(default);
        var handler = new GetPersonAccountsHandler(db, new Dolar());
        var included = (await handler.Handle(new GetPersonAccountsQuery(1, month.Year, month.Month), default)).Single();
        Check(included.TotalOwed == 150 && included.NetOwed == 140 && included.Items.Any(i => i.TransactionID == 1 && i.TypeLabel.Contains("6/6") && i.TypeLabel.Contains("última")),
            "Person accounts include current 6/6 by default with percentage and visible final-installment label");
        var excluded = (await handler.Handle(new GetPersonAccountsQuery(1, month.Year, month.Month, false), default)).Single();
        Check(excluded.TotalOwed == 100 && excluded.NetOwed == 90 && excluded.Items.Count == 3 && excluded.DiscountAmount == 10,
            "Final installment filter removes only final card share and preserves other charges and discount");
        var previous = month.AddMonths(-1);
        var historical = (await handler.Handle(new GetPersonAccountsQuery(1, previous.Year, previous.Month, false), default)).Single();
        Check(historical.Items.Any(i => i.TransactionID == 1 && i.TypeLabel.Contains("5/6")),
            "Filtering final installments does not exclude same purchase while it is 5/6 in prior month");
        var next = month.AddMonths(1);
        var future = (await handler.Handle(new GetPersonAccountsQuery(1, next.Year, next.Month, true), default)).Single();
        Check(!future.Items.Any(i => i.TransactionID == 1) && future.Items.Any(i => i.TransactionID == 2),
            "Include final installments never carries 6/6 into following month as a new debt");
        var usdFinal = new CreditCardTransaction { ID = 3, Account = usd, Amount = 10, CategoryID = 1, Description = "Última USD",
            TransactionDate = month.AddMonths(-5), ActualInstallment = 6, Installments = 6,
            SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 1, Percentage = 25 } } };
        db.Add(usdFinal); await db.SaveChangesAsync(default);
        included = (await handler.Handle(new(1, month.Year, month.Month, true), default)).Single();
        excluded = (await handler.Handle(new(1, month.Year, month.Month, false), default)).Single();
        Check(included.NetOwed - excluded.NetOwed == 3800,
            "Final installment inclusion respects ARS and USD conversion and each person's percentage");
        db.Add(new CreditCardTransactionCobro { PersonID = 1, CreditCardTransactionID = 1, CreatedAt = DateTime.Today });
        await db.SaveChangesAsync(default);
        included = (await handler.Handle(new(1, month.Year, month.Month, true), default)).Single();
        Check(!included.Items.Any(i => i.TransactionID == 1), "Include final installments does not revive an individually collected installment");
        Check(!PersonCreditCardBalanceHelper.ShouldInclude(final, month, DateTime.Today, Array.Empty<DateTime>(), true),
            "Final installment option respects a full collection already registered for that cycle");
        db.Add(new Person { ID = 2, UserID = 1, Name = "Cuenta cerrada" });
        var snapshot = new FixedIncome { UserID = 1, AccountID = 2, CategoryID = 2, PersonID = 2, Name = "Cierre",
            Amount = 500, ReceivedAmount = 200, CollectionYearMonth = month.ToString("yyyy-MM"), Active = true, ReceiptDay = 1 };
        db.Add(snapshot); await db.SaveChangesAsync(default);
        var closedOn = (await handler.Handle(new(1, month.Year, month.Month, true), default)).Single(p => p.PersonID == 2);
        var closedOff = (await handler.Handle(new(1, month.Year, month.Month, false), default)).Single(p => p.PersonID == 2);
        Check(closedOn.NetOwed == 300 && closedOff.NetOwed == 300 && snapshot.Amount == 500 && snapshot.ReceivedAmount == 200,
            "Final installment viewing option preserves frozen closing and partial payments without mutating data");
        snapshot.LastGeneratedDate = DateTime.Today; await db.SaveChangesAsync(default);
        Check((await handler.Handle(new(1, month.Year, month.Month, true), default)).Single(p => p.PersonID == 2).NetOwed == 0,
            "Final installment option never reopens a fully collected frozen account");
        Check((await handler.Handle(new(2, month.Year, month.Month, true), default)).Count == 0,
            "Final installment accounts remain isolated by user");
    }
    private sealed class Dolar : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) => GetDolarBolsaAsync();
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(1500m);
    }
}
