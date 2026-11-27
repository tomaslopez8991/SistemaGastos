using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Application.Features.Transactions.Handlers;

public class GetCreditCardTotalsHandler(IApplicationDbContext context)
    : IRequestHandler<GetCreditCardTotalsQuery, CreditCardTotalsDto>
{
    public async Task<CreditCardTotalsDto> Handle(GetCreditCardTotalsQuery request, CancellationToken cancellationToken)
    {
        var totals = await context.CreditCardTransaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserId)
            .GroupBy(t => new { t.Fixed, t.Account.Currency })
            .Select(g => new { g.Key.Fixed, g.Key.Currency, Total = g.Sum(t => t.Amount) })
            .ToListAsync(cancellationToken);

        decimal Get(bool isFixed, string currency) =>
            totals.FirstOrDefault(x => x.Fixed == isFixed && x.Currency == currency)?.Total ?? 0;

        var cardAccounts = await context.Account
            .AsNoTracking()
            .Where(a => a.UserID == request.UserId && a.Type == AccountType.TarjetaCredito)
            .ToListAsync(cancellationToken);
        var purchases = await context.CreditCardTransaction.AsNoTracking()
            .Where(t => t.Account.UserID == request.UserId)
            .GroupBy(t => t.AccountID)
            .Select(g => new { AccountID = g.Key, Amount = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountID, x => x.Amount, cancellationToken);
        var allStatements = await context.FixedExpense.AsNoTracking()
            .Where(f => f.UserID == request.UserId && f.CreditCardAccountID.HasValue
                && f.PaymentYearMonth != null)
            .ToListAsync(cancellationToken);

        var statements = allStatements.Where(f => !f.RolledOverDate.HasValue).ToList();
        var statementIds = allStatements.Select(f => f.ID).ToArray();
        var payments = await context.Transaction.AsNoTracking().Where(t => t.FixedExpenseID.HasValue
            && statementIds.Contains(t.FixedExpenseID.Value)).GroupBy(t => t.FixedExpenseID!.Value)
            .Select(g => new { Id = g.Key, Amount = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.Id, x => x.Amount, cancellationToken);
        var details = new List<CreditCardStatementDetailDto>();
        foreach (var card in cardAccounts)
        {
            var latest = statements.Where(f => f.CreditCardAccountID == card.ID)
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
            if (latest == null) continue;
            var previous = allStatements.Where(f => f.CreditCardAccountID == card.ID
                && string.CompareOrdinal(f.PaymentYearMonth, latest.PaymentYearMonth) < 0)
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
            details.Add(CreditCardStatementDetailHelper.Build(card, latest, payments.GetValueOrDefault(latest.ID),
                purchases.GetValueOrDefault(card.ID), previous));
        }

        decimal Pending(string currency) =>
            cardAccounts.Where(x => x.Currency == currency).Sum(account =>
            {
                var nextDueMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)
                    .AddMonths(account.DueMonthOffset ?? 1).ToString("yyyy-MM");
                var latest = statements.Where(f => f.CreditCardAccountID == account.ID)
                    .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
                // Un resumen compuesto ya incluye consumos y capital anterior.
                // Si aún no cerró el ciclo, combinar los consumos vigentes con
                // el saldo del último resumen, que ya tiene los pagos descontados.
                return latest?.PaymentYearMonth == nextDueMonth && latest.StatementPurchases.HasValue
                    ? Math.Max(0, latest.Amount)
                    : Math.Max(0, purchases.GetValueOrDefault(account.ID) + (latest?.Amount ?? 0));
            });

        return new CreditCardTotalsDto(
            TotalArs: Pending("ARS"),
            TotalUsd: Pending("USD"),
            FixedArs: Get(true, "ARS"),
            FixedUsd: Get(true, "USD"),
            VariableArs: Get(false, "ARS"),
            VariableUsd: Get(false, "USD")
        ) { StatementDetails = details };
    }
}
