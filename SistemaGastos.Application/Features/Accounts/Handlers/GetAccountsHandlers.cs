using AutoMapper;
using AutoMapper.QueryableExtensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Accounts.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.ViewModels;

namespace SistemaGastos.Application.Features.Accounts.Handlers;

public class GetAccountsHandlers(IApplicationDbContext context, IMapper mapper, ICurrentUserService user)
    : IRequestHandler<GetAccountsQuery, List<AccountDto>>,
      IRequestHandler<GetAccountByIdQuery, AccountDto?>
{
    // 1. Obtener TODAS las cuentas del usuario (para la grilla)
    public async Task<List<AccountDto>> Handle(GetAccountsQuery request, CancellationToken cancellationToken)
    {
        if (user.UserId == null) return [];

        var entities = await context.Account.AsNoTracking()
            .Where(a => a.Login.ID == user.UserId).OrderBy(a => a.Name).ToListAsync(cancellationToken);
        var accounts=mapper.Map<List<AccountDto>>(entities);

        return await WithClosingMinimum(accounts, cancellationToken);
    }

    // 2. Obtener UNA cuenta por ID (para editar)
    public async Task<AccountDto?> Handle(GetAccountByIdQuery request, CancellationToken cancellationToken)
    {
        if (user.UserId == null) return null;

        var entity = await context.Account.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ID == request.Id && a.Login.ID == user.UserId,cancellationToken);
        var account=entity==null?null:mapper.Map<AccountDto>(entity);
        return account == null ? null : (await WithClosingMinimum(new() { account }, cancellationToken)).Single();
    }

    private async Task<List<AccountDto>> WithClosingMinimum(List<AccountDto> accounts, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.ID).ToArray();
        var statements = await context.FixedExpense.AsNoTracking().Where(f => f.UserID == user.UserId
            && f.CreditCardAccountID.HasValue && ids.Contains(f.CreditCardAccountID.Value)
            && !f.RolledOverDate.HasValue && !f.LastGeneratedDate.HasValue && f.StatementMinimumPayment.HasValue)
            .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID)
            .Select(f => new { AccountId = f.CreditCardAccountID!.Value, f.StatementMinimumPayment,
                f.StatementMinimumEstimatedPercentage, f.PaymentYearMonth }).ToListAsync(ct);
        return accounts.Select(a =>
        {
            var statement = statements.FirstOrDefault(f => f.AccountId == a.ID);
            return statement == null ? a : a with { EffectiveMinimumPayment = statement.StatementMinimumPayment,
                MinimumPaymentIsEstimated = statement.StatementMinimumEstimatedPercentage.HasValue,
                MinimumPaymentYearMonth = statement.PaymentYearMonth };
        }).ToList();
    }

    public class GetAccountTotalsHandler(IApplicationDbContext context, ICurrentUserService user)
    : IRequestHandler<GetAccountTotalsQuery, List<AccountTotalDto>>
    {
        public async Task<List<AccountTotalDto>> Handle(GetAccountTotalsQuery request, CancellationToken cancellationToken)
        {
            if (user.UserId == null) return [];

            var accountTotals = await context.Account
                .Where(a => a.Login.ID == user.UserId)
                .ToListAsync(cancellationToken);

            return accountTotals
                .GroupBy(a => a.Currency)
                .Select(g => new AccountTotalDto(g.Key, g.Sum(a => a.Balance)))
                .ToList();
        }
    }
}
