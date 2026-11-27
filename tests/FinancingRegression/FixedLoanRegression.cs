using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Queries;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class FixedLoanRegression
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static async Task Reject(Func<Task> action, string label)
    {
        try { await action(); } catch (FluentValidation.ValidationException) { Console.WriteLine("PASS " + label); return; }
        throw new Exception(label);
    }
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var bank = new Account { ID = 1, UserID = 1, Name = "Banco", Currency = "ARS", Type = AccountType.Banco, Balance = 10000 };
        db.AddRange(new Person { ID = 1, UserID = 1, Name = "Persona propia" }, bank, new Category { ID = 1, Name = "Préstamo", Type = "Gasto" }); await db.SaveChangesAsync(default);
        var first = new DateTime(DateTime.Today.Year + 1, 1, 31);
        var terms = new LoanTermsDto { OriginalPrincipal = 9000, TotalInstallments = 12, RemainingInstallments = 3,
            PayoffAmount = 2500, PayoffQuoteDate = DateTime.Today };
        var create = new CreateFixedExpenseHandler(db);
        var command = new CreateFixedExpenseCommand { UserID = 1, Name = "Préstamo fijo", AccountID = 1, CategoryID = 1,
            Amount = 1000, PaymentDay = 31, StartDate = first, LoanTerms = terms };
        var id = await create.Handle(command, default);
        var expense = await db.FixedExpense.Include(f => f.Loan).SingleAsync(f => f.ID == id);
        Check(expense.LoanID.HasValue && expense.Loan!.RemainingInstallments == 3 && !await db.TmpTransaction.AnyAsync() && bank.Balance == 10000,
            "Fixed loan creates one fixed expense, no planned transactions and no new principal credit");
        var mapper = new AutoMapper.MapperConfiguration(c => c.AddProfile<SistemaGastos.Application.Mappings.MappingProfile>()).CreateMapper();
        var form = await new GetFixedExpenseFormHandler(db, mapper).Handle(new GetFixedExpenseFormQuery(1, id), default);
        Check(form.Expense.LoanTerms?.RemainingInstallments == 3 && form.Expense.Loan?.PayoffAmount == 2500,
            "Fixed expense form reloads loan terms and bank payoff quote");
        var daily = new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual());
        for (int offset = 0; offset < 4; offset++)
        {
            var month = first.AddMonths(offset);
            var calendar = await daily.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            var items = calendar.Days.SelectMany(d => d.Items).Where(i => i.Loan != null).ToList();
            Check(offset == 3 ? items.Count == 0 : items.Count == 1 && items[0].SourceType == "GastoFijo"
                && items[0].LoanInstallmentNumber == 10 + offset && items[0].Day == month.Day,
                "Fixed loan calendar shows only bounded fixed installments, month " + month.ToString("yyyy-MM"));
        }
        var projection = await new GetProjectedBalancesHandler(db, new FixedDolar()).Handle(new GetProjectedBalancesQuery(1), default);
        var projectedMonth = projection.Single(m => m.Year == first.Year && m.Month == first.Month);
        Check(projectedMonth.FixedExpenses == 1000 && projectedMonth.ManualExpenses == 0,
            "Fixed loan counts once as fixed expense rather than planned expense");
        var list = await new GetAllFixedExpensesHandler(db, new FixedDolar(), new NoAccrual())
            .Handle(new GetAllFixedExpensesQuery(1, first.Year, first.Month), default);
        Check(list.Single().Loan?.RemainingInstallments == 3 && list.Single().LoanInstallmentNumber == 10,
            "Fixed expense list exposes loan state and payable installment number");
        var pay = new ProcessFixedExpensePaymentHandler(db, new NoAccrual());
        await Reject(() => pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1), default),
            "Fixed loan rejects unversioned generic pay request");
        await pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1, 10), default);
        Check(bank.Balance == 9000 && expense.Loan!.RemainingInstallments == 2 && expense.StartDate == first.AddMonths(1)
            && db.Transaction.Single().LoanInstallmentNumber == 10 && db.Transaction.Single().FixedExpenseID == id,
            "Fixed loan payment debits once, links history and advances first pending month to February");
        await Reject(() => pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1, 10), default),
            "Repeated fixed loan installment request cannot pay the next installment accidentally");
        Check(bank.Balance == 9000 && await db.Transaction.CountAsync() == 1, "Rejected repeated fixed loan payment leaves money and history unchanged");
        var revised = new LoanTermsDto { OriginalPrincipal = 9000, TotalInstallments = 12, RemainingInstallments = 2,
            PayoffAmount = 1800, PayoffQuoteDate = DateTime.Today };
        await new UpdateFixedExpenseHandler(db).Handle(new UpdateFixedExpenseCommand { ID = id, UserID = 1, AccountID = 1,
            CategoryID = 1, Name = "Préstamo actualizado", Amount = 1000, PaymentDay = 31,
            StartDate = first.AddMonths(1), LoanTerms = revised }, default);
        Check(expense.Loan!.PayoffAmount == 1800 && await db.Transaction.CountAsync() == 1, "Fixed loan edit updates quote while preserving paid history");
        await pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1, 11), default);
        Check(expense.StartDate == first.AddMonths(2) && expense.StartDate.Value.Day == 31,
            "Fixed loan retains day-31 anchor after February payment");
        await pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1, 12), default);
        Check(expense.Loan!.RemainingInstallments == 0 && !expense.Active && bank.Balance == 7000,
            "Final fixed loan installment deactivates recurring expense and closes loan");
        await Reject(() => pay.Handle(new ProcessFixedExpensePaymentCommand(id, 1, 12), default), "Closed fixed loan cannot be paid again");
        var closedCalendar = await daily.Handle(new GetDailyBalancesQuery(1, first.Year, first.Month, 1), default);
        Check(!closedCalendar.Days.SelectMany(d => d.Items).Any(i => i.Loan != null), "Closed fixed loan leaves no future calendar installment");

        var secondId = await create.Handle(command with { Name = "A cancelar" }, default);
        var second = await db.FixedExpense.SingleAsync(f => f.ID == secondId);
        await new SettleLoanHandler(db).Handle(new SettleLoanCommand(second.LoanID!.Value, 1, 2500, DateTime.Today), default);
        Check(!second.Active && second.Loan!.RemainingInstallments == 0 && bank.Balance == 4500
            && db.Transaction.Single(t => t.LoanID == second.LoanID).FixedExpenseID == second.ID,
            "Early settlement deactivates linked fixed expense and records payoff once");
        await Reject(() => new ToggleFixedExpenseActiveHandler(db).Handle(new ToggleFixedExpenseActiveCommand(second.ID, 1), default),
            "Closed fixed loan cannot reactivate as unlimited recurring expense");
        await Reject(() => new DeleteFixedExpenseHandler(db).Handle(new DeleteFixedExpenseCommand(second.ID, 1), default),
            "Fixed loan history cannot be deleted through generic expense deletion");
        // Reproduce the form's monthly-date override without changing the bank schedule.
        var thirdId=await create.Handle(command with {Name="Préstamo reprogramado",PaymentDay=2,StartDate=new DateTime(first.Year,1,2),
            LoanTerms=new LoanTermsDto{OriginalPrincipal=9000,TotalInstallments=12,RemainingInstallments=3}},default);
        var monthlyDate=new DateTime(first.Year,1,1);
        await new RescheduleProjectionItemHandler(db).Handle(new(1,"GastoFijo",thirdId,monthlyDate.Year,monthlyDate.Month,2,1,false),default);
        var edited=await new GetFixedExpenseFormHandler(db,mapper).Handle(new(1,thirdId,monthlyDate.Year,monthlyDate.Month),default);
        Check(edited.Expense.PaymentDay==1 && edited.Expense.StartDate==monthlyDate.AddDays(1) && edited.Expense.LoanTerms!.PaymentDay==2,
            "Loan form separates the moved day for this month from the first unpaid installment's original schedule");
        var update=new UpdateFixedExpenseCommand{ID=thirdId,UserID=1,Name="Préstamo editado",AccountID=1,CategoryID=1,Currency="ARS",
            Amount=1050,PaymentDay=edited.Expense.PaymentDay,StartDate=edited.Expense.StartDate,LoanTerms=edited.Expense.LoanTerms,
            Year=monthlyDate.Year,Month=monthlyDate.Month};
        Check(await new UpdateFixedExpenseHandler(db).Handle(update,default),"Loan edited from a rescheduled fixed-expense form saves successfully");
        var third=await db.FixedExpense.Include(f=>f.Loan).SingleAsync(f=>f.ID==thirdId);
        var savedForm=await new GetFixedExpenseFormHandler(db,mapper).Handle(new(1,thirdId,monthlyDate.Year,monthlyDate.Month),default);
        Check(savedForm.Expense.Amount==1050 && savedForm.Expense.PaymentDay==1 && third.Amount==1000 && third.PaymentDay==2
            && third.Loan!.PaidInstallments==9 && third.StartDate==monthlyDate.AddDays(1),
            "Monthly amount/date changes preserve the bank schedule, paid installment count and actual balances");
        var beforeOverrides=await db.ProjectionScheduleOverride.CountAsync();
        await Reject(()=>new UpdateFixedExpenseHandler(db).Handle(update with{Month=2,StartDate=new DateTime(first.Year,1,1)},default),
            "An inconsistent first-installment date still returns a useful validation failure");
        Check(!db.ChangeTracker.Entries<ProjectionScheduleOverride>().Any(e=>e.State==EntityState.Added)
            && await db.ProjectionScheduleOverride.CountAsync()==beforeOverrides,"Rejected loan edits do not stage a new monthly override");

        await Reject(() => create.Handle(command with { DistributionEndDay = 31 }, default), "Fixed loan rejects daily distribution");
        await Reject(() => create.Handle(command with { PersonID = 1 }, default), "Fixed loan rejects automatic person attribution");
    }
    private sealed class FixedDolar : IDolarService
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
