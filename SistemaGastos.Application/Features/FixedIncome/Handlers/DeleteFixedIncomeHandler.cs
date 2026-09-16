using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedIncome.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.FixedIncome.Handlers;

public class DeleteFixedIncomeHandler(IApplicationDbContext context)
    : IRequestHandler<DeleteFixedIncomeCommand, bool>
{
    public async Task<bool> Handle(DeleteFixedIncomeCommand request, CancellationToken cancellationToken)
    {
        var income = await context.FixedIncome
            .FirstOrDefaultAsync(f => f.ID == request.ID && f.UserID == request.UserID, cancellationToken);

        if (income is null) return false;

        var scheduleOverrides = await context.ProjectionScheduleOverride
            .Where(o => o.UserID == request.UserID
                     && o.SourceType == "IngresoFijo"
                     && o.SourceID == income.ID)
            .ToListAsync(cancellationToken);
        context.ProjectionScheduleOverride.RemoveRange(scheduleOverrides);

        // Los cobros de persona son snapshots de un único mes. Se conservan
        // inactivos como marca de supresión para que la sincronización del cierre
        // no vuelva a crearlos al reiniciar la aplicación.
        if (income.PersonID.HasValue && !string.IsNullOrEmpty(income.CollectionYearMonth))
        {
            income.Active = false;
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }

        // Nullificar FK en Transaction antes de eliminar (NO ACTION en la constraint
        // impide cascade automático para evitar ciclos con Account/Category Cascade)
        var linkedTransactions = await context.Transaction
            .Where(t => t.FixedIncomeID == request.ID)
            .ToListAsync(cancellationToken);

        foreach (var t in linkedTransactions)
            t.FixedIncomeID = null;

        context.FixedIncome.Remove(income);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
