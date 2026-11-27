using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class UpdateTmpTransactionHandler(IApplicationDbContext context)
    : IRequestHandler<UpdateTmpTransactionCommand, bool>
{
    public async Task<bool> Handle(UpdateTmpTransactionCommand request, CancellationToken cancellationToken)
    {
        await SistemaGastos.Application.Helpers.OwnershipGuard.LinksAsync(context, request.UserID, request.AccountID, request.CategoryID, null, cancellationToken);
        var existing = await context.TmpTransaction
            .FirstOrDefaultAsync(t => t.ID == request.ID && t.UserID == request.UserID, cancellationToken);

        if (existing == null)
            return false;

        if (existing.LoanID.HasValue || request.Loan != null)
        {
            var terms = request.Loan ?? throw new FluentValidation.ValidationException("No se puede quitar la modalidad préstamo a una cuota vinculada.");
            if (request.DistributionEndDay.HasValue)
                throw new FluentValidation.ValidationException("Las cuotas no se reparten por días.");
            await SistemaGastos.Application.Helpers.LoanProjectionHelper.ValidateAsync(context, request.UserID, request.AccountID,
                request.CategoryID, terms, request.Amount, request.DateTransaction, request.Currency, cancellationToken);
            var loan = existing.LoanID.HasValue
                ? await context.Loan.SingleAsync(l => l.ID == existing.LoanID && l.UserID == request.UserID, cancellationToken)
                : new SistemaGastos.Domain.Models.Loan { UserID = request.UserID };
            if (loan.SettledAt.HasValue) throw new FluentValidation.ValidationException("El préstamo ya está cancelado.");
            if (existing.LoanID.HasValue && terms.TotalInstallments - terms.RemainingInstallments != loan.PaidInstallments)
                throw new FluentValidation.ValidationException("Las cuotas pagadas no se modifican desde la edición; registrá los pagos pendientes.");
            var pending = existing.LoanID.HasValue
                ? await context.TmpTransaction.Where(t => t.LoanID == loan.ID && t.UserID == request.UserID).ToListAsync(cancellationToken)
                : new List<SistemaGastos.Domain.Models.TmpTransaction> { existing };
            if (!existing.LoanID.HasValue)
            {
                // Al convertir registros recurrentes, reutilizar únicamente coincidencias exactas.
                var dates = Enumerable.Range(0, terms.RemainingInstallments)
                    .Select(i => {
                        var month = request.DateTransaction!.Value.AddMonths(i);
                        return new DateTime(month.Year, month.Month, Math.Min(terms.PaymentDay ?? request.DateTransaction.Value.Day,
                            DateTime.DaysInMonth(month.Year, month.Month)));
                    }).ToList();
                var matches = await context.TmpTransaction.Where(t => t.UserID == request.UserID && t.ID != existing.ID
                    && t.LoanID == null && t.Description == existing.Description && t.AccountID == existing.AccountID
                    && t.CategoryID == existing.CategoryID && t.Currency == existing.Currency && t.Amount == existing.Amount
                    && t.DistributionEndDay == null && t.ExcludedDays == null && t.DayAmountOverrides == null
                    && t.DateTransaction.HasValue && dates.Contains(t.DateTransaction.Value)).ToListAsync(cancellationToken);
                pending.AddRange(matches);
                if (pending.GroupBy(t => t.DateTransaction).Any(g => g.Count() > 1))
                    throw new FluentValidation.ValidationException("Hay cuotas duplicadas en una misma fecha. Revisá esos registros antes de vincular el préstamo.");
                context.Loan.Add(loan);
            }
            SistemaGastos.Application.Helpers.LoanProjectionHelper.Apply(loan, terms, request.Amount, request.Description,
                request.Currency, request.AccountID!.Value, request.CategoryID);
            // Reutilizar filas evita colisiones del índice único de cuotas en una sola operación.
            var schedule = SistemaGastos.Application.Helpers.LoanProjectionHelper.Schedule(loan, request.DateTransaction!.Value).ToList();
            pending = pending.OrderBy(t => t.LoanInstallmentNumber).ThenBy(t => t.DateTransaction).ThenBy(t => t.ID).ToList();
            for (int i = 0; i < schedule.Count; i++)
            {
                var row = i < pending.Count ? pending[i] : schedule[i];
                var source = schedule[i];
                row.Loan = loan; row.LoanInstallmentNumber = source.LoanInstallmentNumber;
                row.Description = source.Description; row.Amount = source.Amount; row.Currency = source.Currency;
                row.AccountID = source.AccountID; row.CategoryID = source.CategoryID; row.DateTransaction = source.DateTransaction;
                row.DistributionEndDay = null; row.ExcludedDays = null; row.DayAmountOverrides = null;
                if (i >= pending.Count) context.TmpTransaction.Add(row);
            }
            context.TmpTransaction.RemoveRange(pending.Skip(schedule.Count));
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        existing.Description = request.Description;
        existing.Amount = request.Amount;
        existing.Currency = request.Currency;
        existing.CategoryID = request.CategoryID;
        existing.AccountID = (int)request.AccountID;
        existing.DateTransaction = request.DateTransaction;
        existing.DistributionEndDay = request.DistributionEndDay;
        existing.ExcludedDays = request.ExcludedDays;

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
