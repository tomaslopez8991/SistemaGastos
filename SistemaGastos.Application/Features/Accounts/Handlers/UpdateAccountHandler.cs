using AutoMapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Accounts.Commands;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.Accounts.Handlers;

public class UpdateAccountHandler(IApplicationDbContext context, IMapper mapper, ICurrentUserService user)
    : IRequestHandler<UpdateAccountCommand, bool>
{
    public async Task<bool> Handle(UpdateAccountCommand request, CancellationToken cancellationToken)
    {
        request.Dto.CreditCardConfiguration?.Validate();
        if (user.UserId == null) return false;
        if (request.Dto.MinimumPaymentManualOverride < 0
            || (request.Dto.ConfirmStatementMinimum && !request.Dto.MinimumPaymentManualOverride.HasValue)) return false;

        var entity = await context.Account
            .FirstOrDefaultAsync(a => a.ID == request.Dto.ID && a.Login.ID == user.UserId, cancellationToken);

        if (entity == null) return false;

        if (entity.ClosingDay != request.Dto.ClosingDay || entity.DueDay != request.Dto.DueDay
            || entity.DueMonthOffset != request.Dto.DueMonthOffset)
        {
            var statements = await context.FixedExpense
                .Where(f => f.UserID == user.UserId && f.CreditCardAccountID == entity.ID
                    && f.PaymentYearMonth != null)
                .ToListAsync(cancellationToken);
            foreach (var statement in statements)
            {
                if (!DateTime.TryParseExact($"{statement.PaymentYearMonth}-01", "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var month)) continue;
                var days = DateTime.DaysInMonth(month.Year, month.Month);
                statement.StatementDueDate ??= month.AddDays(Math.Clamp(statement.PaymentDay, 1, days) - 1);
                if (entity.ClosingDay.HasValue)
                    statement.FinancingClosingDate ??= month.AddDays(Math.Clamp(entity.ClosingDay.Value, 1, days) - 1);
            }
        }

        if (entity.Type == SistemaGastos.Domain.Enums.AccountType.TarjetaCredito
            && request.Dto.MinimumPaymentManualOverride.HasValue
            && (entity.MinimumPaymentManualOverride != request.Dto.MinimumPaymentManualOverride || request.Dto.ConfirmStatementMinimum))
        {
            var latest = await context.FixedExpense.Where(f => f.UserID == user.UserId
                && f.CreditCardAccountID == entity.ID && f.StatementClosingDate.HasValue
                && !f.RolledOverDate.HasValue && !f.LastGeneratedDate.HasValue)
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefaultAsync(cancellationToken);
            if (latest != null)
            {
                latest.StatementMinimumPayment = request.Dto.MinimumPaymentManualOverride;
                latest.StatementMinimumEstimatedPercentage = null;
                latest.StatementMinimumDetails = null;
            }
        }
        var existingConfiguration=entity.CreditCardConfigurationJson;
        mapper.Map(request.Dto, entity);
        if(request.Dto.CreditCardConfiguration==null)entity.CreditCardConfigurationJson=existingConfiguration;

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
