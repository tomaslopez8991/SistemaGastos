using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Budgets.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;
using SistemaGastos.Application.Helpers;

namespace SistemaGastos.Application.Features.Budgets.Handlers;

public class SaveBudgetHandler(IApplicationDbContext context)
    : IRequestHandler<SaveBudgetCommand, bool>
{
    public async Task<bool> Handle(SaveBudgetCommand request, CancellationToken cancellationToken)
    {
        var dto = request.Dto;
        if (dto.PeriodYear < 1900 || dto.PeriodYear > 9998 || dto.PeriodMonth is < 1 or > 12 || dto.AmountLimit <= 0)
            throw new InvalidOperationException("Ingresá un período y límite válidos.");
        if (dto.DistributionMode is not ("None" or "Daily" or "Weekdays" or "Selected"))
            throw new InvalidOperationException("Distribución de presupuesto inválida.");
        var days = dto.DistributionMode == "Selected"
            ? BudgetDistributionHelper.ParseDays(dto.DistributionDays, dto.PeriodYear, dto.PeriodMonth) : new List<int>();
        if (dto.DistributionMode == "Selected" && days.Count == 0)
            throw new InvalidOperationException("Elegí al menos un día para distribuir el presupuesto.");
        var normalizedDays = days.Count > 0 ? string.Join(",", days) : null;

        var exists = await context.Budget.AnyAsync(b =>
            b.UserID == request.UserId &&
            b.CategoryID == dto.CategoryID &&
            b.PeriodMonth == dto.PeriodMonth &&
            b.PeriodYear == dto.PeriodYear &&
            b.ID != dto.ID, cancellationToken);

        if (exists)
            throw new InvalidOperationException("Ya tienes un presupuesto definido para esta categoría en ese mes.");

        if (dto.ID > 0)
        {
            var existing = await context.Budget.FindAsync([dto.ID], cancellationToken);
            if (existing == null || existing.UserID != request.UserId) return false;

            existing.CategoryID = dto.CategoryID;
            existing.AmountLimit = dto.AmountLimit;
            existing.PeriodMonth = dto.PeriodMonth;
            existing.PeriodYear = dto.PeriodYear;
            existing.DistributionMode = dto.DistributionMode;
            existing.DistributionDays = normalizedDays;

            context.Budget.Update(existing);
        }
        else
        {
            var budget = new Budget
            {
                UserID = request.UserId,
                CategoryID = dto.CategoryID,
                AmountLimit = dto.AmountLimit,
                PeriodMonth = dto.PeriodMonth,
                PeriodYear = dto.PeriodYear,
                DistributionMode = dto.DistributionMode,
                DistributionDays = normalizedDays
            };
            context.Budget.Add(budget);
        }

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
