using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class LoanRegression
{
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS " + label); }
    private static async Task Reject(Func<Task> operation, string label)
    {
        try { await operation(); }
        catch (UnauthorizedAccessException) { Console.WriteLine("PASS " + label); return; }
        catch (FluentValidation.ValidationException) { Console.WriteLine("PASS " + label); return; }
        catch (Exception e) when (e.Message == "Transacción temporal no encontrada") { Console.WriteLine("PASS " + label); return; }
        throw new Exception(label);
    }
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var bank = new Account { ID = 1, UserID = 1, Name = "Banco", Currency = "ARS", Type = AccountType.Banco, Balance = 100000 };
        db.AddRange(bank, new Account { ID = 2, UserID = 2, Name = "Otro", Currency = "ARS", Type = AccountType.Banco },
            new Category { ID = 1, Name = "Préstamo", Type = "Gasto" });
        await db.SaveChangesAsync(default);
        var firstDue = new DateTime(DateTime.Today.Year + 1, 1, 31);
        var terms = new LoanTermsDto { OriginalPrincipal = 9000, TotalInstallments = 12, RemainingInstallments = 3,
            PayoffAmount = 2500, PayoffQuoteDate = DateTime.Today };
        var create = new CreateTmpTransactionHandler(db);
        var command = new CreateTmpTransactionCommand { UserID = 1, AccountID = 1, CategoryID = 1,
            Description = "Banco préstamo", Amount = 1000, DateTransaction = firstDue, Loan = terms };
        Check(await create.Handle(command, default) == 3 && bank.Balance == 100000,
            "Loan creates only remaining installments without crediting original principal again");
        var loan = await db.Loan.SingleAsync();
        var rows = await db.TmpTransaction.OrderBy(t => t.DateTransaction).ToListAsync();
        Check(rows.Select(t => t.LoanInstallmentNumber).SequenceEqual(new int?[] { 10, 11, 12 })
            && rows[1].DateTransaction == firstDue.AddMonths(1) && rows[2].DateTransaction == firstDue.AddMonths(2),
            "Loan preserves installment numbering and month-end dates across February");
        Check(loan.PaidInstallments == 9 && loan.ScheduledRemainingAmount == 3000 && loan.PayoffAmount == 2500,
            "Loan keeps original principal, scheduled balance and bank payoff quote separate");
        var calendar = await new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual())
            .Handle(new GetDailyBalancesQuery(1, firstDue.Year, firstDue.Month, 1), default);
        var monthlyList = await new GetTransactionsByMonthHandler(db)
            .Handle(new GetTransactionsByMonthQuery(1, firstDue.Year, firstDue.Month), default);
        Check(monthlyList.Single().Loan?.ScheduledRemainingAmount == 3000
            && monthlyList.Single().Description.Contains("10/12"), "Loan details and installment number appear in monthly list");
        var projected = await new GetProjectedBalancesHandler(db, new FixedDolar()).Handle(new GetProjectedBalancesQuery(1), default);
        Check(projected.Single(m => m.Year == firstDue.Year && m.Month == firstDue.Month).ManualExpenses == 1000,
            "Monthly projection includes installment once rather than adding original principal or payoff quote");
        var item = calendar.Days.SelectMany(d => d.Items).Single(i => i.Loan != null);
        Check(item.Loan!.RemainingInstallments == 3 && item.Amount == 1000 && item.LoanInstallmentNumber == 10,
            "Loan installment and full loan details appear in daily projection");
        var form = await new GetTmpTransactionFormHandler(db, new FixedDolar())
            .Handle(new GetTmpTransactionFormQuery(1, rows[2].ID), default);
        Check(form.Transaction.ID == rows[0].ID && form.Transaction.LoanTerms?.RemainingInstallments == 3,
            "Editing any loan installment loads the complete pending plan from its first due date");
        var update = new UpdateTmpTransactionHandler(db);
        Check(await update.Handle(new UpdateTmpTransactionCommand { ID = rows[1].ID, UserID = 1, AccountID = 1,
            CategoryID = 1, Description = "Banco préstamo actualizado", Currency = "ARS", Amount = 1100,
            DateTransaction = firstDue, Loan = terms }, default), "Loan plan can update all remaining installments together");
        Check(await db.TmpTransaction.CountAsync() == 3 && await db.TmpTransaction.AllAsync(t => t.Amount == 1100),
            "Loan update changes pending installments without creating duplicates");
        var confirm = new ConfirmTmpTransactionDayHandler(db);
        await Reject(() => confirm.Handle(new ConfirmTmpTransactionDayCommand(rows[1].ID, rows[1].DateTransaction!.Value.Day, 1), default),
            "Loan cannot pay a later installment before the first pending installment");
        await Reject(() => confirm.Handle(new ConfirmTmpTransactionDayCommand(rows[0].ID, firstDue.Day, 2), default),
            "Another user cannot pay a loan installment");
        Check(await confirm.Handle(new ConfirmTmpTransactionDayCommand(rows[0].ID, firstDue.Day, 1), default)
            && loan.RemainingInstallments == 2 && bank.Balance == 98900 && loan.PayoffAmount == null,
            "Loan installment payment debits once, reduces pending count and invalidates old payoff quote");
        Check(db.Transaction.Single().LoanID == loan.ID && db.Transaction.Single().LoanInstallmentNumber == 10
            && db.Transaction.Single().Date == DateTime.Today, "Loan payment preserves loan linkage and actual payment date");
        await Reject(() => confirm.Handle(new ConfirmTmpTransactionDayCommand(rows[0].ID, firstDue.Day, 1), default),
            "Loan installment cannot be paid twice");
        await Reject(() => update.Handle(new UpdateTmpTransactionCommand { ID = rows[1].ID, UserID = 1, AccountID = 1,
            CategoryID = 1, Amount = 1100, Description = "Banco préstamo", DateTransaction = firstDue.AddMonths(1), Loan = terms }, default),
            "Loan editing cannot change already-paid installment count");
        var revisedTerms = new LoanTermsDto { OriginalPrincipal = 9000, TotalInstallments = 12, RemainingInstallments = 2,
            PayoffAmount = 1900, PayoffQuoteDate = DateTime.Today };
        await update.Handle(new UpdateTmpTransactionCommand { ID = rows[1].ID, UserID = 1, AccountID = 1,
            CategoryID = 1, Amount = 1100, Description = "Banco préstamo actualizado", DateTransaction = firstDue.AddMonths(1), Loan = revisedTerms }, default);
        Check(await db.TmpTransaction.CountAsync() == 2 && db.Transaction.Single().Amount == 1100 && loan.PayoffAmount == 1900,
            "Loan quote and remaining plan can update after payment while preserving paid transaction");
        Check(await db.TmpTransaction.MaxAsync(t => t.DateTransaction) == firstDue.AddMonths(2),
            "Editing payoff quote after February retains original day-31 anchor for March");
        var settle = new SettleLoanHandler(db);
        await Reject(() => settle.Handle(new SettleLoanCommand(loan.ID, 2, 1900, DateTime.Today), default),
            "Another user cannot settle the loan");
        await Reject(() => settle.Handle(new SettleLoanCommand(loan.ID, 1, -1, DateTime.Today), default),
            "Loan settlement rejects invalid amount");
        Check(await settle.Handle(new SettleLoanCommand(loan.ID, 1, 1900, DateTime.Today), default)
            && loan.RemainingInstallments == 0 && bank.Balance == 97000 && !await db.TmpTransaction.AnyAsync(),
            "Early payoff debits bank amount once and removes all pending installments");
        Check(await db.Transaction.CountAsync() == 2 && loan.PayoffAmount == 1900 && loan.SettledAt == DateTime.Today,
            "Early payoff preserves previous installment history and records actual settlement amount");
        await Reject(() => settle.Handle(new SettleLoanCommand(loan.ID, 1, 1900, DateTime.Today), default),
            "Settled loan cannot debit the account again");
        await Reject(() => create.Handle(command with { AccountID = 2 }, default), "Loan creation rejects other user's account");
        await Reject(() => create.Handle(command with { Loan = new LoanTermsDto { OriginalPrincipal = 1000,
            TotalInstallments = 2, RemainingInstallments = 3 } }, default), "Loan rejects pending count greater than total");
        await Reject(() => create.Handle(command with { Currency = "USD" }, default), "Loan rejects mismatched payment account currency");
        await Reject(() => create.Handle(command with { DistributionEndDay = 31 }, default), "Loan rejects per-day distribution");

        // Convert existing monthly records rather than create duplicate monthly installments.
        var old1 = new TmpTransaction { UserID = 1, AccountID = 1, CategoryID = 1, Description = "Préstamo anterior",
            Amount = 500, DateTransaction = firstDue, Currency = "ARS", EsRecurrente = false };
        var old2 = new TmpTransaction { UserID = 1, AccountID = 1, CategoryID = 1, Description = "Préstamo anterior",
            Amount = 500, DateTransaction = firstDue.AddMonths(1), Currency = "ARS", EsRecurrente = false };
        db.AddRange(old1, old2); await db.SaveChangesAsync(default);
        await update.Handle(new UpdateTmpTransactionCommand { ID = old1.ID, UserID = 1, AccountID = 1, CategoryID = 1,
            Description = "Préstamo anterior", Amount = 500, DateTransaction = firstDue,
            Loan = new LoanTermsDto { OriginalPrincipal = 900, TotalInstallments = 2, RemainingInstallments = 2 } }, default);
        Check(await db.TmpTransaction.CountAsync() == 2 && old1.LoanID == old2.LoanID && old1.LoanID != null,
            "Converting recurring projections reuses exact existing monthly records without duplicate installments");
        await Reject(() => new DeleteTmpTransactionsHandler(db).Handle(new DeleteTmpTransactionsCommand(new List<long> { old1.ID }, 1), default),
            "Loan installment cannot be deleted independently from its plan");
        await confirm.Handle(new ConfirmTmpTransactionDayCommand(old1.ID, firstDue.Day, 1), default);
        await confirm.Handle(new ConfirmTmpTransactionDayCommand(old2.ID, firstDue.AddMonths(1).Day, 1), default);
        Check(old1.Loan!.SettledAt.HasValue && old1.Loan.RemainingInstallments == 0 && !await db.TmpTransaction.AnyAsync(),
            "Paying the final installment closes loan and clears its projection");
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
