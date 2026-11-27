using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Queries;
using SistemaGastos.Application.Features.Persons.Commands;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Features.Persons.Queries;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class ClosedStatementRegression
{
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var expenseCategory = new Category { ID = 1, Name = "Tarjeta de crédito", Type = "Gasto" };
        var incomeCategory = new Category { ID = 2, Name = "Cobros", Type = "Ingreso" };
        var bank = new Account { ID = 1, UserID = 1, Name = "Santander", Currency = "ARS", Type = AccountType.Banco };
        var ars = new Account { ID = 2, UserID = 1, Name = "VISA ARS", Currency = "ARS", Type = AccountType.TarjetaCredito,
            ClosingDay = 1, DueDay = DateTime.DaysInMonth(month.Year, month.Month), DueMonthOffset = 0, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate };
        var usd = new Account { ID = 3, UserID = 1, Name = "VISA USD", Currency = "USD", Type = AccountType.TarjetaCredito,
            ClosingDay = 1, DueDay = DateTime.DaysInMonth(month.Year, month.Month), DueMonthOffset = 0, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate };
        var person = new Person { ID = 1, UserID = 1, Name = "Persona", CollectionDay = 4 };
        db.AddRange(new Login { ID = 1, Username = "test", Email = "test@example.invalid", Password = "test" },
            expenseCategory, incomeCategory, bank, ars, usd, person);
        var consumption = new CreditCardTransaction { ID = 1, AccountID = 2, Account = ars, CategoryID = 1,
            Amount = 1000m, Description = "Consumo", TransactionDate = month, Fixed = true,
            SharedWith = new List<CreditCardTransactionPerson> { new() { PersonID = 1, Percentage = 50m } } };
        db.AddRange(consumption, new CreditCardTransaction { ID = 2, AccountID = 3, Account = usd,
            CategoryID = 1, Amount = 65.49m, Description = "USD", TransactionDate = month, Fixed = true },
            new Transaction { ID = 1, AccountID = 1, Account = bank, CategoryID = 1, Category = expenseCategory,
                PersonID = 1, Amount = 100m, Description = "Otro consumo", Date = month });
        await db.SaveChangesAsync(default);
        var dolar = new FixedDolar();
        var sync = new SyncCreditCardFixedExpensesHandler(db, dolar);
        // Primer día: el cierre aún no pasó. Inyectar el mismo contrato de
        // registros cerrados para que la regresión sea independiente del día.
        if (DateTime.Today.Day == 1)
        {
            db.AddRange(new FixedExpense { UserID = 1, AccountID = 1, CategoryID = 1, CreditCardAccountID = 2,
                    Name = "Total TC", Amount = 1012m, StatementPurchases = 1000m, FinancingStampTax = 12m,
                    Currency = "ARS", Active = true, PaymentDay = DateTime.DaysInMonth(month.Year, month.Month), PaymentYearMonth = month.ToString("yyyy-MM") },
                new FixedExpense { UserID = 1, AccountID = 1, CategoryID = 1, CreditCardAccountID = 3,
                    Name = "Total TC USD", Amount = 65.49m, StatementPurchases = 65.49m,
                    Currency = "USD", Active = true, PaymentDay = DateTime.DaysInMonth(month.Year, month.Month), PaymentYearMonth = month.ToString("yyyy-MM") },
                new FixedIncome { UserID = 1, AccountID = 1, CategoryID = 2, PersonID = 1,
                    Name = "Cuenta de Persona", Amount = 600m, Active = true, ReceiptDay = 4,
                    CollectionYearMonth = month.ToString("yyyy-MM") });
            await db.SaveChangesAsync(default);
        }
        await sync.Handle(new(1, month.Year, month.Month), default);
        var arsStatement = await db.FixedExpense.SingleAsync(f => f.CreditCardAccountID == 2);
        var usdStatement = await db.FixedExpense.SingleAsync(f => f.CreditCardAccountID == 3);
        var originalArs = arsStatement.Amount;
        var personSnapshot = await db.FixedIncome.SingleAsync(f => f.PersonID == 1);
        if (personSnapshot.Amount != 600m) throw new Exception("Closing must capture card and other attributed consumption");
        db.CreditCardTransaction.RemoveRange(db.CreditCardTransaction);
        await db.SaveChangesAsync(default);
        await sync.Handle(new(1, month.Year, month.Month), default);
        if (arsStatement.Amount != originalArs || usdStatement.Amount != 65.49m || personSnapshot.Amount != 600m)
            throw new Exception("Deleting consumption must not mutate ARS/USD or person closing snapshots");
        Console.WriteLine("PASS ARS/USD and person snapshots survive consumption deletion and repeated sync");
        var persons = new GetPersonAccountsHandler(db, dolar);
        if ((await persons.Handle(new(1, month.Year, month.Month), default)).Single().NetOwed != 600m)
            throw new Exception("Person accounts must use the frozen monthly total");
        var calendar = new GetDailyBalancesHandler(db, dolar, new NoAccrual());
        var days = await calendar.Handle(new(1, month.Year, month.Month), default);
        if (days.Days.Where(d => DateTime.Parse(d.Date).Date < DateTime.Today)
            .Any(d => d.Items.Any(i => !i.IsOverdue && !i.IsRecorded)
                || d.Income != d.Items.Where(i=>i.IsRecorded && i.IsIncome).Sum(i=>i.Amount)
                || d.Expense != d.Items.Where(i=>i.IsRecorded && !i.IsIncome).Sum(i=>i.Amount)))
            throw new Exception("Past calendar entries must remain explicitly overdue or recorded without inflating actual cash totals");
        Console.WriteLine("PASS Calendar preserves past entries as overdue or recorded without altering actual cash totals");
        if (days.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "Personas" && !i.IsOverdue).Sum(i => i.Amount) != (DateTime.Today.Day <= 4 ? 600m : 0m)
            || days.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 3).Sum(i => i.Amount) != 98235m)
            throw new Exception("Calendar must retain person snapshot and native USD converted to ARS");
        Console.WriteLine("PASS Calendar and person accounts retain frozen closing totals without duplicate consumption");
        var monthly = await new GetProjectedBalancesHandler(db, dolar).Handle(new(1), default);
        if (monthly.Single(m => m.Key == month.ToString("yyyy-MM")).PersonsReceivable != 600m)
            throw new Exception("Monthly projection must include frozen receivables exactly once");
        Console.WriteLine("PASS Monthly projection agrees with frozen person calendar total");
        var collect = new RegisterPersonPaymentHandler(db);
        if (!await collect.Handle(new(1, 1, 1, 200m), default)
            || (await persons.Handle(new(1, month.Year, month.Month), default)).Single().NetOwed != 400m)
            throw new Exception("Partial collection must reduce, not clear, frozen person debt");
        if (!await collect.Handle(new(1, 1, 1, 400m), default)
            || (await persons.Handle(new(1, month.Year, month.Month), default)).Single().NetOwed != 0m)
            throw new Exception("Full collection must settle frozen person debt");
        Console.WriteLine("PASS Partial and full collections update only the frozen remaining debt");
        await new UpdateFixedExpenseHandler(db).Handle(new UpdateFixedExpenseCommand {
            ID = usdStatement.ID, UserID = 1, Name = usdStatement.Name, Amount = 70m, Currency = "USD",
            AccountID = 1, CategoryID = 1, PaymentDay = DateTime.DaysInMonth(month.Year, month.Month) }, default);
        await sync.Handle(new(1, month.Year, month.Month), default);
        var list = await new GetAllFixedExpensesHandler(db, dolar, new NoAccrual()).Handle(new(1, month.Year, month.Month), default);
        if (list.Single(f => f.ID == usdStatement.ID).TcTotalAmount != 105000m || usdStatement.Amount != 70m)
            throw new Exception("Closed USD statement must be editable and use statement amount, not account balance");
        Console.WriteLine("PASS Fixed expenses expose editable closed USD statement and preserve explicit corrections");
        var next = month.AddMonths(1);
        db.Add(new Person { ID = 2, UserID = 1, Name = "Otra persona", CollectionDay = 4 });
        var futureSnapshot = new FixedIncome { UserID = 1, AccountID = 1, CategoryID = 2, PersonID = 2,
            Name = "Cuenta cerrada", Amount = 300m, Active = true, ReceiptDay = 4,
            CollectionYearMonth = next.ToString("yyyy-MM") };
        db.Add(futureSnapshot);
        await db.SaveChangesAsync(default);
        await new SistemaGastos.Application.Features.FixedIncome.Handlers.ProcessFixedIncomeReceiptHandler(db, dolar)
            .Handle(new(futureSnapshot.ID, 1, 100m, 1), default);
        if ((await persons.Handle(new(1, next.Year, next.Month), default)).Single(p => p.PersonID == 2).NetOwed != 200m
            || futureSnapshot.LastGeneratedDate.HasValue)
            throw new Exception("Fixed-income partial receipt must not settle the whole closed person account");
        Console.WriteLine("PASS Partial receipt through fixed income preserves the closed account remainder");
        var form = await new GetTmpTransactionFormHandler(db, dolar).Handle(new(1, null, next.Year, next.Month), default);
        if (form.Transaction.DateTransaction.Value.Month != next.Month
            || form.NextMonths.First().Value != next.ToString("yyyy-MM"))
            throw new Exception("Planning form must anchor its date and recurring months to the selected month");
        var create = new CreateTmpTransactionHandler(db);
        foreach (var categoryId in new[] { 1, 2 })
            await create.Handle(new CreateTmpTransactionCommand { UserID = 1, AccountID = 1, CategoryID = categoryId,
                Description = "Dividido", Amount = 100m, DateTransaction = next, EsRecurrente = true,
                MesesSeleccionados = new() { next.ToString("yyyy-MM"), next.AddMonths(1).ToString("yyyy-MM") },
                DistributionEndDay = 4, ExcludedDays = "2,3" }, default);
        foreach (var target in new[] { next, next.AddMonths(1) })
        {
            var result = await calendar.Handle(new(1, target.Year, target.Month), default);
            var planned = result.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "Planificado").ToList();
            if (planned.Count != 4 || planned.Where(i => i.IsIncome).Sum(i => i.Amount) != 100m
                || planned.Where(i => !i.IsIncome).Sum(i => i.Amount) != 100m
                || planned.Any(i => i.Day != 1 && i.Day != 4))
                throw new Exception("Created expense and income must appear on selected days in each selected month");
        }
        Console.WriteLine("PASS Recurring income/expense appear in calendar across months with exact daily distribution");
        if (SistemaGastos.Application.Helpers.DistributionHelper.Distribute(100m, 31, 31, new(), 28).Single().Key != 28)
            throw new Exception("Day 31 must clamp to the last day of short months");
        Console.WriteLine("PASS Daily distributions remain visible in short months");
    }

    private sealed class FixedDolar : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) => GetDolarBolsaAsync();
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(1500m);
    }
    private sealed class NoAccrual : IAccountInterestService
    {
        public Task RunAccrualAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecalculateAsync(int userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int userId, CancellationToken cancellationToken = default) => Task.FromResult(0m);
    }
}
