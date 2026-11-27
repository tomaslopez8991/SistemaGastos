using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Features.Persons.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class PersonDiscountRegression
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    public static async Task RunAsync()
    {
        var month = CreditCardCycleHelper.MonthStart(DateTime.Today);
        var person = new Person { ID = 1, UserID = 4, Name = "Persona", CollectionDay = 5, DiscountAmount = 100m,
            DiscountInstallments = 3, DiscountStartYearMonth = month.ToString("yyyy-MM"), DiscountDescription = "Saldo prestado" };
        Check(PersonDiscountHelper.ForMonth(person, month).Amount == 33.33m
            && PersonDiscountHelper.ForMonth(person, month.AddMonths(1), true).Amount == 33.33m
            && PersonDiscountHelper.ForMonth(person, month.AddMonths(2), true).Amount == 33.34m,
            "Discount installments round to exactly the recorded total and continue after prior collections");
        Check(PersonDiscountHelper.ForMonth(person, month.AddMonths(-1)).Amount == 0
            && PersonDiscountHelper.ForMonth(person, month.AddMonths(3)).Amount == 0,
            "Monthly discount only applies from its starting statement through its final installment");
        var second = PersonDiscountHelper.ForMonth(person, month.AddMonths(1));
        Check(second.InstallmentNumber == 2 && second.RemainingInstallments == 2 && second.Details!.Contains("2/3"),
            "Discount identifies current installment, concept and remaining installments");
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        person.DiscountAmount = null; person.DiscountInstallments = null; person.DiscountStartYearMonth = null;
        var bank = new Account { ID = 1, UserID = 4, Name = "Banco", Currency = "ARS", Type = AccountType.Banco, Balance = 500m };
        var card = new Account { ID = 2, UserID = 4, Name = "VISA", Currency = "ARS", Type = AccountType.TarjetaCredito, DueMonthOffset = 0, ClosingDay = 1 };
        var old = new FixedIncome { ID = 10, UserID = 4, PersonID = 1, AccountID = 1, CategoryID = 2, Name = "Cierre previo",
            Amount = 50m, ReceivedAmount = 50m, LastGeneratedDate = month.AddDays(-1), CollectionYearMonth = month.AddMonths(-1).ToString("yyyy-MM"), StatementYearMonth = month.AddMonths(-1).ToString("yyyy-MM") };
        var current = new FixedIncome { ID = 11, UserID = 4, PersonID = 1, AccountID = 1, CategoryID = 2, Name = "Cierre actual",
            Amount = 100m, Active = true, ReceiptDay = 5, CollectionYearMonth = month.ToString("yyyy-MM"), StatementYearMonth = month.ToString("yyyy-MM") };
        var future = new FixedIncome { ID = 12, UserID = 4, PersonID = 1, AccountID = 1, CategoryID = 2, Name = "Cierre futuro",
            Amount = 100m, Active = true, ReceiptDay = 5, CollectionYearMonth = month.AddMonths(1).ToString("yyyy-MM"), StatementYearMonth = month.AddMonths(1).ToString("yyyy-MM") };
        db.AddRange(person, bank, card, old, current, future,
            new Person { ID = 2, UserID = 5, Name = "Otra persona" },
            new Category { ID = 1, Name = "Gastos", Type = "Gasto" }, new Category { ID = 2, Name = "Cobros", Type = "Ingreso" },
            new CreditCardTransaction { ID = 1, Account = card, CategoryID = 1, Amount = 100m, Description = "Consumo",
                TransactionDate = month, Fixed = true, SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 1, Percentage = 100 } } });
        await db.SaveChangesAsync(default);
        var save = new SavePersonHandler(db);
        var command = new SavePersonCommand(4, 1, "Persona", 5, 100m, null, 3, month.ToString("yyyy-MM"), "Saldo prestado", true);
        Check(await save.Handle(command, default) == 1 && person.DiscountAmount == 100m && person.DiscountInstallments == 3,
            "Person settings persist total debt, installment count, starting month and concept");
        Check(current.Amount == 66.67m && current.PersonDiscountGrossAmount == 100m && future.Amount == 66.67m,
            "Saving a discount adjusts existing unpaid closing totals while retaining gross amounts");
        await save.Handle(command, default);
        Check(current.Amount == 66.67m && current.PersonDiscountAmount == 33.33m && bank.Balance == 500m,
            "Saving again does not duplicate the discount or produce a cash movement");
        Check(old.Amount == 50m && old.ReceivedAmount == 50m && old.PersonDiscountGrossAmount == null,
            "Previously collected closings retain their historical totals and receipts");
        await save.Handle(new(4, 1, "Persona renombrada", null, null, null, UpdateCollectionSettings: false), default);
        Check(person.DiscountAmount == 100m && person.DiscountInstallments == 3 && person.CollectionDay == 5,
            "Renaming a person does not erase their discount agreement or collection configuration");
        var accounts = new GetPersonAccountsHandler(db, new Rates());
        var view = (await accounts.Handle(new(4, month.Year, month.Month), default)).Single();
        Check(view.NetOwed == 66.67m && view.TotalOwed == 100m && view.DiscountAmount == 33.33m
            && view.DiscountTotalAmount == 100m && view.DiscountDetails!.Contains("1/3"),
            "Account card exposes gross, monthly discount, net and installment detail separately");
        var receive = new RegisterPersonPaymentHandler(db, new Rates());
        Check(!await receive.Handle(new(1, 4, 1, 100m, null, month.ToString("yyyy-MM")), default),
            "Receipt cannot collect the gross amount when only the discounted net is owed");
        Check(!await receive.Handle(new(1, 4, 1, 100m, 1, month.ToString("yyyy-MM")), default),
            "Individual gross card collection cannot bypass the account discount");
        Check(await receive.Handle(new(1, 4, 1, 66.67m, null, month.ToString("yyyy-MM")), default)
            && current.ReceivedAmount == 66.67m && current.LastGeneratedDate.HasValue && bank.Balance == 566.67m,
            "Collecting discounted net settles only the actual receivable and credits the actual cash");
        var next = month.AddMonths(1);
        var nextView = (await accounts.Handle(new(4, next.Year, next.Month), default)).Single();
        Check(nextView.NetOwed == 66.67m && nextView.DiscountAmount == 33.33m && nextView.DiscountDetails!.Contains("2/3"),
            "Collecting the first period does not remove the second monthly discount");
        Check(await save.Handle(new(4, 2, "Intruso", 5, 99m, null, 1, month.ToString("yyyy-MM"), null, true), default) == 0,
            "Discount configuration cannot edit another user's person");
        try { await save.Handle(command with { DiscountInstallments = 0 }, default); throw new Exception("Expected invalid count"); }
        catch (ArgumentException) { }
        Check(person.DiscountInstallments == 3, "Invalid installment plan is rejected before persistence");
        await save.Handle(command with { DiscountAmount = 600m, DiscountInstallments = 3, DiscountStartYearMonth = next.ToString("yyyy-MM") }, default);
        nextView = (await accounts.Handle(new(4, next.Year, next.Month), default)).Single();
        Check(nextView.NetOwed == -100m && future.Amount == 0m && future.PersonDiscountAmount == 200m,
            "Discount above the gross receivable is displayed as balance in the person's favor without negative cash income");
        Check(current.Amount == 66.67m && current.ReceivedAmount == 66.67m,
            "Changing future installments preserves the previously collected discounted closing");
        await save.Handle(command with { DiscountAmount = null, DiscountStartYearMonth = next.ToString("yyyy-MM") }, default);
        Check(future.Amount == 100m && future.PersonDiscountAmount == 0m && person.DiscountInstallments == null,
            "Removing future discount restores unpaid gross without rewriting previous receipts");
    }
    private sealed class Rates : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(1500m);
    }
}
