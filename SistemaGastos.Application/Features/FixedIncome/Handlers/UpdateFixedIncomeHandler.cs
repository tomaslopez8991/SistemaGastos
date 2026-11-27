using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedIncome.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.FixedIncome.Handlers;

public class UpdateFixedIncomeHandler(IApplicationDbContext context)
    : IRequestHandler<UpdateFixedIncomeCommand, bool>
{
    public async Task<bool> Handle(UpdateFixedIncomeCommand request, CancellationToken cancellationToken)
    {
        await SistemaGastos.Application.Helpers.OwnershipGuard.LinksAsync(context, request.UserID, request.AccountID, request.CategoryID, null, cancellationToken);
        var income = await context.FixedIncome
            .FirstOrDefaultAsync(f => f.ID == request.ID && f.UserID == request.UserID, cancellationToken);

        if (income is null) return false;

        if ((request.Year.HasValue || request.Month.HasValue) && !income.PersonID.HasValue)
        {
            if (request.Year is not >= 1 or > 9999 || request.Month is not >= 1 or > 12 || request.Amount <= 0)
                throw new InvalidOperationException("Mes o importe inválido.");
            if (income.Currency != request.Currency)
                throw new InvalidOperationException("Para cambiar la moneda editá la configuración general del registro.");
            await SistemaGastos.Application.Helpers.MonthlyProjectionHelper.SaveAsync(context, request.UserID,
                "IngresoFijo", income.ID, request.Year.Value, request.Month.Value,
                income.ReceiptDay, request.ReceiptDay, request.Amount, cancellationToken);
            request = request with { Amount = income.Amount, ReceiptDay = income.ReceiptDay };
        }

        income.Name = request.Name;
        income.Amount = request.Amount;
        income.Currency = request.Currency;
        income.AccountID = request.AccountID;
        income.CategoryID = request.CategoryID;
        income.ReceiptDay = request.ReceiptDay;
        income.LogoUrl = request.LogoUrl;
        income.StartDate = request.StartDate;
        income.DistributionEndDay = request.DistributionEndDay;
        income.ExcludedDays = request.ExcludedDays;

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
