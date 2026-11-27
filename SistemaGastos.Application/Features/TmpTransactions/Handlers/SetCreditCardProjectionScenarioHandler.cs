using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class SetCreditCardProjectionScenarioHandler(IApplicationDbContext context)
    : IRequestHandler<SetCreditCardProjectionScenarioCommand, bool>
{
    public async Task<bool> Handle(SetCreditCardProjectionScenarioCommand request, CancellationToken cancellationToken)
    {
        if (request.Month is < 1 or > 12) return false;
        if (!Enum.IsDefined(request.Mode)) return false;
        if (!Enum.IsDefined(request.DistributionStrategy)) return false;
        if (request.Mode == TcProjectionMode.Personalizado && (!request.CustomAmount.HasValue || request.CustomAmount <= 0))
            return false;

        if (request.Year is < 1 or > 9999) return false;
        // A custom target remains explicitly per currency; never copy the same ARS target to both legs.
        if (request.ApplyToGroup && request.Mode == TcProjectionMode.Personalizado) return false;
        var cards = await context.Account.Where(a => a.UserID == request.UserID
            && a.Type == AccountType.TarjetaCredito).ToListAsync(cancellationToken);
        var anchor = cards.FirstOrDefault(a => a.ID == request.AccountID);
        if (anchor == null) return false;
        var selected = request.ApplyToGroup
            ? cards.Where(a => CreditCardAccountGroupHelper.GetKey(a) == CreditCardAccountGroupHelper.GetKey(anchor)).ToList()
            : new List<Account> { anchor };
        var key = $"{request.Year:D4}-{request.Month:D2}";
        var ids = selected.Select(a => a.ID).ToArray();
        var existing = await context.CreditCardProjectionScenario.Where(x => x.UserID == request.UserID
            && ids.Contains(x.AccountID) && x.YearMonth == key).ToListAsync(cancellationToken);
        foreach (var card in selected)
        {
            var scenario = existing.FirstOrDefault(x => x.AccountID == card.ID);
            if (scenario is null)
            {
                scenario = new CreditCardProjectionScenario { AccountID = card.ID, UserID = request.UserID, YearMonth = key };
                context.CreditCardProjectionScenario.Add(scenario);
            }
            scenario.Mode = request.Mode;
            scenario.DistributionStrategy = request.DistributionStrategy;
            scenario.CustomAmount = request.Mode == TcProjectionMode.Personalizado ? request.CustomAmount : null;
            scenario.UpdatedAt = DateTime.UtcNow;
        }
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
