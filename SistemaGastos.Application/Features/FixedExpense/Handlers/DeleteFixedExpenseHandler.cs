using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class DeleteFixedExpenseHandler(IApplicationDbContext context)
    : IRequestHandler<DeleteFixedExpenseCommand, bool>
{
    public async Task<bool> Handle(DeleteFixedExpenseCommand request, CancellationToken cancellationToken)
    {
        var expense = await context.FixedExpense
            .FirstOrDefaultAsync(f => f.ID == request.ID && f.UserID == request.UserID, cancellationToken);

        if (expense == null)
            throw new Exception("Gasto fijo no encontrado");

        if (InterestExpenseHelper.IsLiveAccrual(expense, DateTime.Today))
            throw new InvalidOperationException("El interés del mes en curso todavía se calcula diariamente y no puede eliminarse.");

        if (expense.LoanID.HasValue) throw new FluentValidation.ValidationException("Gestioná las cuotas desde el préstamo: editar plan, pagar cuota o cancelar. No se pausa ni elimina como gasto indefinido.");

        // Las FK de movimientos e historial son NO ACTION para preservar el registro
        // contable. Desvinculamos los movimientos y quitamos sólo los metadatos que
        // pertenecen al gasto antes de eliminarlo.
        var linkedTransactions = await context.Transaction
            .Where(t => t.FixedExpenseID == expense.ID)
            .ToListAsync(cancellationToken);
        foreach (var transaction in linkedTransactions)
            transaction.FixedExpenseID = null;

        var linkedCardTransactions = await context.CreditCardTransaction
            .Where(t => t.FixedExpenseID == expense.ID)
            .ToListAsync(cancellationToken);
        foreach (var transaction in linkedCardTransactions)
            transaction.FixedExpenseID = null;

        var history = await context.FixedExpenseHistory
            .Where(h => h.FixedExpenseID == expense.ID)
            .ToListAsync(cancellationToken);
        context.FixedExpenseHistory.RemoveRange(history);

        var scheduleOverrides = await context.ProjectionScheduleOverride
            .Where(o => o.UserID == request.UserID
                     && o.SourceType == "GastoFijo"
                     && o.SourceID == expense.ID)
            .ToListAsync(cancellationToken);
        context.ProjectionScheduleOverride.RemoveRange(scheduleOverrides);

        context.FixedExpense.Remove(expense);

        await context.SaveChangesAsync(cancellationToken);

        return true;
    }
}
