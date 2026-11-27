using MediatR;
using Microsoft.EntityFrameworkCore;
using FluentValidation;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;
public class SettleLoanHandler(IApplicationDbContext context) : IRequestHandler<SettleLoanCommand, bool>
{
    public async Task<bool> Handle(SettleLoanCommand request, CancellationToken cancellationToken)
    {
        var loan = await context.Loan.SingleOrDefaultAsync(l => l.ID == request.LoanID && l.UserID == request.UserID, cancellationToken)
            ?? throw new ValidationException("Préstamo no encontrado.");
        if (loan.SettledAt.HasValue || loan.RemainingInstallments <= 0)
            throw new ValidationException("El préstamo ya no tiene cuotas pendientes.");
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount || request.PaymentDate.Date > DateTime.Today || request.PaymentDate.Year < 1900)
            throw new ValidationException("Revisá el importe y la fecha de cancelación.");
        var lastPaymentDate = await context.Transaction.Where(t => t.LoanID == loan.ID)
            .Select(t => (DateTime?)t.Date).MaxAsync(cancellationToken);
        if (lastPaymentDate.HasValue && request.PaymentDate.Date < lastPaymentDate.Value.Date)
            throw new ValidationException("La cancelación no puede ser anterior al último pago registrado.");
        var account = await context.Account.SingleAsync(a => a.ID == loan.AccountID && a.UserID == request.UserID, cancellationToken);
        var pending = await context.TmpTransaction.Where(t => t.LoanID == loan.ID && t.UserID == request.UserID).ToListAsync(cancellationToken);
        var linkedExpense = await context.FixedExpense.SingleOrDefaultAsync(f => f.LoanID == loan.ID && f.UserID == request.UserID, cancellationToken);
        if (linkedExpense != null) linkedExpense.Active = false;
        account.Balance -= request.Amount;
        context.Transaction.Add(new Transaction { FixedExpenseID = linkedExpense?.ID, LoanID = loan.ID, AccountID = loan.AccountID, CategoryID = loan.CategoryID,
            Amount = request.Amount, Date = request.PaymentDate.Date, Description = "Cancelación anticipada - " + loan.Description });
        loan.PayoffAmount = request.Amount; loan.PayoffQuoteDate = request.PaymentDate.Date; loan.SettledAt = request.PaymentDate.Date;
        context.TmpTransaction.RemoveRange(pending);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
