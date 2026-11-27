using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class ProcessFixedExpensePaymentHandler(
    IApplicationDbContext context,
    IAccountInterestService accountInterestService)
    : IRequestHandler<ProcessFixedExpensePaymentCommand, PaymentResultDto>
{
    public async Task<PaymentResultDto> Handle(ProcessFixedExpensePaymentCommand request, CancellationToken cancellationToken)
    {
        var expense = await context.FixedExpense
            .Include(x => x.Loan)
            .Include(x => x.Account)
            .Include(x => x.Category)
            .Include(x => x.CreditCardAccount)
            .FirstOrDefaultAsync(x => x.ID == request.FixedExpenseID && x.UserID == request.UserID, cancellationToken);

        if (expense == null)
            throw new InvalidOperationException($"Fixed expense with ID {request.FixedExpenseID} not found");

        await SistemaGastos.Application.Helpers.OwnershipGuard.LinksAsync(context, request.UserID, expense.AccountID, expense.CategoryID, expense.PersonID, cancellationToken);
        await OverdueProjectionHelper.EnsureUnmanagedAsync(context,request.UserID,"GastoFijo",expense.ID,request.OccurrenceDate,cancellationToken);
        var currentMonth = (request.OccurrenceDate ?? (expense.Loan == null ? null : LoanProjectionHelper.FirstPendingDate(expense)) ?? DateTime.Today).ToString("yyyy-MM");
        var monthlyRows = await context.ProjectionScheduleOverride.AsNoTracking()
            .Where(o => o.UserID == request.UserID && o.YearMonth == currentMonth).ToListAsync(cancellationToken);
        var effectiveAmount = MonthlyProjectionHelper.Amount(monthlyRows, "GastoFijo", expense.ID, expense.Amount);

        if (expense.Loan != null)
        {
            var loan = expense.Loan;
            var ordinal = loan.PaidInstallments + 1;
            if (!expense.Active || loan.SettledAt.HasValue || loan.RemainingInstallments <= 0
                || request.ExpectedLoanInstallmentNumber != ordinal || !expense.StartDate.HasValue)
                throw new FluentValidation.ValidationException("La cuota ya no está pendiente. Actualizá la pantalla antes de pagar.");
            var firstPendingDate = LoanProjectionHelper.FirstPendingDate(expense)!.Value;
            var paidAt = DateTime.Today;
            var transaction = new Transaction { LoanID = loan.ID, LoanInstallmentNumber = ordinal,
                FixedExpenseID = expense.ID, AccountID = expense.AccountID, CategoryID = expense.CategoryID,
                Amount = effectiveAmount, Date = paidAt, Description = $"{expense.Name} · cuota {ordinal}/{loan.TotalInstallments}" };
            expense.Account.Balance -= effectiveAmount;
            loan.PaidInstallments++; loan.PayoffAmount = null; loan.PayoffQuoteDate = null;
            // The schedule marker follows the installment being settled; the transaction retains the actual payment date.
            expense.LastGeneratedDate = firstPendingDate;
            if (loan.RemainingInstallments == 0) { loan.SettledAt = paidAt; expense.Active = false; }
            else {
                var nextMonth = firstPendingDate.AddMonths(1);
                expense.StartDate = new DateTime(nextMonth.Year, nextMonth.Month,
                    Math.Min(expense.PaymentDay, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month)));
            }
            context.Transaction.Add(transaction);
            await context.SaveChangesAsync(cancellationToken);
            return new PaymentResultDto { TransactionID = transaction.ID, Amount = effectiveAmount,
                AccountName = expense.Account.Name, PaymentDate = paidAt, Message = "Cuota pagada; préstamo actualizado." };
        }
        var paymentDate = DateTime.Now;
        int transactionID;
        string message;

        // ✅ LÓGICA: Pago de resumen de TC (auto-generado: debita banco + acredita TC)
        if (expense.CreditCardAccountID.HasValue && expense.CreditCardAccount != null)
        {
            var transaction = new Transaction
            {
                Description = $"Pago TC: {expense.CreditCardAccount.Name}",
                Amount = effectiveAmount,
                Date = paymentDate,
                AccountID = expense.AccountID,
                CategoryID = expense.CategoryID,
                FixedExpenseID = expense.ID
            };

            expense.Account.Balance -= effectiveAmount;
            expense.CreditCardAccount.Balance += effectiveAmount;

            await context.Transaction.AddAsync(transaction, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);

            transactionID = transaction.ID;
            message = $"Pago de TC registrado y descontado de {expense.Account.Name}";
        }
        // LÓGICA: Decisión según tipo de cuenta del gasto fijo
        else if (expense.Account.Type == AccountType.TarjetaCredito)
        {
            // Crear transacción de tarjeta de crédito (1 cuota)
            var creditCardTransaction = new CreditCardTransaction
            {
                Description = $"Pago: {expense.Name}",
                Amount = effectiveAmount,
                TransactionDate = paymentDate,
                AccountID = expense.AccountID,
                CategoryID = expense.CategoryID,
                Installments = 1,
                ActualInstallment = 1,
                Fixed = true,
                FixedExpenseID = expense.ID
            };

            await context.CreditCardTransaction.AddAsync(creditCardTransaction, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);

            transactionID = creditCardTransaction.ID;
            message = "Pago registrado en tarjeta de crédito";
        }
        else
        {
            // Crear transacción estándar y descontar balance
            var transaction = new Transaction
            {
                Description = $"Pago: {expense.Name}",
                Amount = effectiveAmount,
                Date = paymentDate,
                AccountID = expense.AccountID,
                CategoryID = expense.CategoryID,
                FixedExpenseID = expense.ID
            };

            // Descontar del saldo de la cuenta
            expense.Account.Balance -= effectiveAmount;

            await context.Transaction.AddAsync(transaction, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);

            transactionID = transaction.ID;
            message = "Pago registrado y descontado del saldo";
        }

        // Actualizar fecha de último pago generado
        var managed = OverdueProjectionHelper.MarkManaged(context,request.UserID,"GastoFijo",expense.ID,request.OccurrenceDate);
        if (managed != null) managed.Amount = transactionID;
        expense.LastGeneratedDate = paymentDate;
        await context.SaveChangesAsync(cancellationToken);

        if (InterestExpenseHelper.IsAutomaticInterest(expense))
            await accountInterestService.RunAccrualAsync(cancellationToken);

        return new PaymentResultDto
        {
            TransactionID = transactionID,
            Amount = effectiveAmount,
            AccountName = expense.Account.Name,
            PaymentDate = paymentDate,
            Message = message
        };
    }
}
