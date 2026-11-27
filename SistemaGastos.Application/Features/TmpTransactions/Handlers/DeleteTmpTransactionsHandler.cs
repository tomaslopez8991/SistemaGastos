using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class DeleteTmpTransactionsHandler(IApplicationDbContext context)
    : IRequestHandler<DeleteTmpTransactionsCommand, int>
{
    public async Task<int> Handle(DeleteTmpTransactionsCommand request, CancellationToken cancellationToken)
    {
        var transactions = await context.TmpTransaction
            .Where(t => request.IDs.Contains(t.ID) && t.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        if (!transactions.Any())
            return 0;

        if (transactions.Any(t => t.LoanID.HasValue))
            throw new FluentValidation.ValidationException("No se elimina una cuota aislada de un préstamo. Editá el plan o registrá su cancelación.");
        context.TmpTransaction.RemoveRange(transactions);
        return await context.SaveChangesAsync(cancellationToken);
    }
}
