using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.ViewModels;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Application.Features.Transactions.Handlers;

public class GetCreditCardIndexHandler(IApplicationDbContext context)
    : IRequestHandler<GetCreditCardIndexQuery, CreditCardTransactionIndexVM>
{
    public async Task<CreditCardTransactionIndexVM> Handle(GetCreditCardIndexQuery request, CancellationToken cancellationToken)
    {
        var accounts = await context.Account
            .AsNoTracking()
            .Where(a => a.UserID == request.UserId)
            .OrderBy(a => a.Name)
            .ToListAsync(cancellationToken);

        var categories = await context.Category
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var persons = await context.Person
            .AsNoTracking()
            .Where(p => p.UserID == request.UserId && p.Active)
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);

        var cardGroups = accounts
            .Where(a => a.Type == AccountType.TarjetaCredito)
            .GroupBy(CreditCardAccountGroupHelper.GetKey)
            .Select(group => new CreditCardStatementGroupVM(
                group.OrderBy(a => a.Currency == "ARS" ? 0 : 1).First().ID,
                CreditCardAccountGroupHelper.GetDisplayName(group),
                string.Join(" + ", group.Select(a => a.Currency).Distinct().OrderBy(x => x))))
            .OrderBy(x => x.Name)
            .ToList();

        return new CreditCardTransactionIndexVM
        {
            Accounts = accounts,
            Categories = categories,
            Persons = persons,
            CreditCardGroups = cardGroups
        };
    }
}
