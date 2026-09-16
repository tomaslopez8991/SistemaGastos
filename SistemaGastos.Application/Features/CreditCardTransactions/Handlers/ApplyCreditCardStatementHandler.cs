using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.CreditCardTransactions.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.CreditCardTransactions.Handlers;

public class ApplyCreditCardStatementHandler(IApplicationDbContext context)
    : IRequestHandler<ApplyCreditCardStatementCommand, CreditCardStatementApplyResultDto>
{
    public async Task<CreditCardStatementApplyResultDto> Handle(
        ApplyCreditCardStatementCommand request,
        CancellationToken cancellationToken)
    {
        if (request.Items.Count == 0)
            throw new InvalidOperationException("Seleccioná al menos una diferencia para aplicar.");

        var allAccounts = await context.Account
            .Where(a => a.UserID == request.UserID && a.Type == AccountType.TarjetaCredito)
            .ToListAsync(cancellationToken);
        var anchor = allAccounts.FirstOrDefault(a => a.ID == request.AccountID)
            ?? throw new InvalidOperationException("La tarjeta seleccionada no existe.");
        var groupKey = CreditCardAccountGroupHelper.GetKey(anchor);
        var groupAccounts = allAccounts
            .Where(a => CreditCardAccountGroupHelper.GetKey(a) == groupKey)
            .ToList();
        var accountByCurrency = groupAccounts
            .GroupBy(a => a.Currency.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        Category? category = null;
        if (request.Items.Any(x => x.Action.Equals("Create", StringComparison.OrdinalIgnoreCase)))
        {
            category = await context.Category.FirstOrDefaultAsync(
                c => c.ID == request.CategoryID && c.Type == "Gasto", cancellationToken)
                ?? throw new InvalidOperationException("Seleccioná una categoría de gasto válida para los consumos nuevos.");
        }

        var updateIds = request.Items
            .Where(x => x.Action.Equals("Update", StringComparison.OrdinalIgnoreCase)
                     && x.SystemTransactionID.HasValue)
            .Select(x => x.SystemTransactionID!.Value)
            .Distinct()
            .ToList();
        var existingTransactions = await context.CreditCardTransaction
            .Include(x => x.Account)
            .Include(x => x.Category)
            .Where(x => updateIds.Contains(x.ID)
                     && x.Account != null
                     && x.Account.UserID == request.UserID)
            .ToDictionaryAsync(x => x.ID, cancellationToken);

        await using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var created = 0;
        var updated = 0;

        foreach (var item in request.Items)
        {
            if (item.Amount <= 0 || string.IsNullOrWhiteSpace(item.Description))
                throw new InvalidOperationException("Hay una diferencia con datos incompletos.");
            if (!accountByCurrency.TryGetValue(item.Currency.ToUpperInvariant(), out var targetAccount))
                throw new InvalidOperationException(
                    $"Falta asociar una cuenta {item.Currency} al resumen {CreditCardAccountGroupHelper.GetDisplayName(groupAccounts)}.");

            if (item.Action.Equals("Create", StringComparison.OrdinalIgnoreCase))
            {
                var transaction = new CreditCardTransaction
                {
                    AccountID = targetAccount.ID,
                    CategoryID = category!.ID,
                    TransactionDate = item.Date.Date,
                    Description = item.Description.Trim(),
                    Amount = item.Amount,
                    ActualInstallment = item.ActualInstallment,
                    Installments = item.Installments,
                    Fixed = false
                };
                targetAccount.Balance -= item.Amount;
                context.CreditCardTransaction.Add(transaction);
                created++;
                continue;
            }

            if (!item.Action.Equals("Update", StringComparison.OrdinalIgnoreCase)
                || !item.SystemTransactionID.HasValue
                || !existingTransactions.TryGetValue(item.SystemTransactionID.Value, out var existing)
                || existing.Account is null
                || CreditCardAccountGroupHelper.GetKey(existing.Account) != groupKey)
                throw new InvalidOperationException("No se pudo validar uno de los registros a actualizar.");

            if (existing.Category?.Type == "Gasto") existing.Account.Balance += existing.Amount;
            else if (existing.Category?.Type == "Ingreso") existing.Account.Balance -= existing.Amount;

            existing.AccountID = targetAccount.ID;
            existing.TransactionDate = item.Date.Date;
            existing.Description = item.Description.Trim();
            existing.Amount = item.Amount;
            existing.ActualInstallment = item.ActualInstallment;
            existing.Installments = item.Installments;

            if (existing.Category?.Type == "Ingreso") targetAccount.Balance += item.Amount;
            else targetAccount.Balance -= item.Amount;
            updated++;
        }

        await context.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        return new CreditCardStatementApplyResultDto(created, updated);
    }
}
