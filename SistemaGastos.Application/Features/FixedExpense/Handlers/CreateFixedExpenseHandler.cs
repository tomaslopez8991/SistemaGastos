using MediatR;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class CreateFixedExpenseHandler(IApplicationDbContext context)
    : IRequestHandler<CreateFixedExpenseCommand, int>
{
    public async Task<int> Handle(CreateFixedExpenseCommand request, CancellationToken cancellationToken)
    {
        await SistemaGastos.Application.Helpers.OwnershipGuard.LinksAsync(context, request.UserID, request.AccountID, request.CategoryID, request.PersonID, cancellationToken);
        var expense = new SistemaGastos.Domain.Models.FixedExpense
        {
            UserID = request.UserID,
            Name = request.Name,
            Amount = request.Amount,
            Currency = request.Currency,
            AccountID = request.AccountID,
            CategoryID = request.CategoryID,
            PaymentDay = request.PaymentDay,
            LogoUrl = request.LogoUrl,
            Active = true,
            PersonID = request.PersonID,
            PersonPercentage = request.PersonID.HasValue ? (request.PersonPercentage ?? 100m) : null,
            StartDate = request.StartDate,
            DistributionEndDay = request.DistributionEndDay,
            ExcludedDays = request.ExcludedDays
        };

        await SistemaGastos.Application.Helpers.LoanProjectionHelper.ConfigureFixedExpenseAsync(context, expense, request.LoanTerms,
            request.Amount, request.Name, request.Currency, request.AccountID, request.CategoryID, request.StartDate,
            request.PaymentDay, request.DistributionEndDay, request.PersonID, cancellationToken);
        await context.FixedExpense.AddAsync(expense, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return expense.ID;
    }
}
