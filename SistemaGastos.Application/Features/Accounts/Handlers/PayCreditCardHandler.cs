using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Accounts.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Accounts.Handlers;

public class PayCreditCardHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<PayCreditCardCommand, PaymentResultDto>
{
    public async Task<PaymentResultDto> Handle(PayCreditCardCommand request, CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
            throw new ArgumentException("El monto del pago debe ser mayor a cero.");

        if (request.PaymentDate == default)
            throw new ArgumentException("La fecha del pago es obligatoria.");

        if (request.PaymentDate.Date > DateTime.Today)
            throw new ArgumentException("La fecha del pago no puede ser futura.");

        var tcAccount = await context.Account
            .FirstOrDefaultAsync(a => a.ID == request.TcAccountId
                                   && a.UserID == request.UserId
                                   && a.Type == AccountType.TarjetaCredito,
                cancellationToken)
            ?? throw new InvalidOperationException("Cuenta TC no encontrada.");

        var sourceAccount = await context.Account
            .FirstOrDefaultAsync(a => a.ID == request.SourceAccountId
                                   && a.UserID == request.UserId
                                   && a.Type != AccountType.TarjetaCredito,
                cancellationToken)
            ?? throw new InvalidOperationException("Cuenta de origen no encontrada.");

        if (request.FixedExpenseIds is { Length: > 0 })
            return await PayGroupAsync(request, tcAccount, sourceAccount, cancellationToken);

        var tcFixedExpense = await FindCreditCardExpenseAsync(request, cancellationToken);
        var defaultCategoryId = tcFixedExpense?.CategoryID ?? await context.Category
            .Where(c => c.Type != "Ingreso")
            .OrderByDescending(c => c.Name == "Tarjeta de crédito" || c.Name == "Tarjeta de credito")
            .ThenBy(c => c.ID)
            .Select(c => c.ID)
            .FirstOrDefaultAsync(cancellationToken);

        if (defaultCategoryId == 0)
            throw new InvalidOperationException("Creá al menos una categoría de gasto antes de registrar el pago de la tarjeta.");

        decimal dolarRate = 1m;
        decimal paymentInExpenseCurrency = request.Amount;
        decimal remainingAmountArs = tcFixedExpense?.Amount ?? request.Amount;

        if (tcFixedExpense?.Currency == "USD")
        {
            dolarRate = await dolarService.GetDolarBolsaAsync();
            if (dolarRate <= 0)
                throw new InvalidOperationException("No se pudo obtener la cotización del dólar MEP para registrar el pago.");

            remainingAmountArs = Math.Round(tcFixedExpense.Amount * dolarRate, 2);
            paymentInExpenseCurrency = request.Amount >= remainingAmountArs - 0.01m
                ? tcFixedExpense.Amount
                : request.Amount / dolarRate;
        }

        if (tcFixedExpense != null && request.Amount > remainingAmountArs + 0.01m)
            throw new ArgumentException($"El pago no puede superar el saldo pendiente de {remainingAmountArs:C}.");

        var isTotalPayment = tcFixedExpense == null || request.Amount >= remainingAmountArs - 0.01m;
        var transaction = new Transaction
        {
            Description = $"Pago {(isTotalPayment ? "total" : "parcial")} TC: {tcAccount.Name}",
            Amount = request.Amount,
            Date = request.PaymentDate.Date,
            AccountID = sourceAccount.ID,
            CategoryID = defaultCategoryId,
            FixedExpenseID = tcFixedExpense?.ID
        };

        sourceAccount.Balance -= request.Amount;
        var paymentInCardCurrency = tcAccount.Currency == "USD"
            ? paymentInExpenseCurrency
            : request.Amount;
        tcAccount.Balance += paymentInCardCurrency;
        await context.Transaction.AddAsync(transaction, cancellationToken);

        string remainingMessage = string.Empty;
        if (tcFixedExpense != null)
        {
            tcFixedExpense.Amount -= paymentInExpenseCurrency;
            if (tcFixedExpense.Amount <= 0)
            {
                tcFixedExpense.Amount = 0;
                tcFixedExpense.LastGeneratedDate = request.PaymentDate.Date;
                remainingMessage = " - saldo del mes cubierto.";
            }
            else
            {
                if (!tcFixedExpense.Name.StartsWith("Saldo restante", StringComparison.OrdinalIgnoreCase))
                    tcFixedExpense.Name = $"Saldo restante - {tcFixedExpense.Name}";

                var remainingArs = tcFixedExpense.Currency == "USD"
                    ? Math.Round(tcFixedExpense.Amount * dolarRate, 2)
                    : tcFixedExpense.Amount;
                remainingMessage = tcFixedExpense.Currency == "USD"
                    ? $" - remanente: USD {tcFixedExpense.Amount:N2} (aprox. {remainingArs:C})."
                    : $" - remanente: {remainingArs:C}.";
            }
        }

        await context.SaveChangesAsync(cancellationToken);

        return new PaymentResultDto
        {
            TransactionID = transaction.ID,
            Amount = request.Amount,
            AccountName = sourceAccount.Name,
            PaymentDate = transaction.Date,
            Message = $"Pago {(isTotalPayment ? "total" : "parcial")} de ${request.Amount:N2} registrado desde {sourceAccount.Name}{remainingMessage}"
        };
    }

    private async Task<PaymentResultDto> PayGroupAsync(PayCreditCardCommand request, Account anchor,
        Account source, CancellationToken ct)
    {
        if (source.Currency != "ARS")
            throw new ArgumentException("El pago unificado en pesos requiere una cuenta de origen ARS.");
        var ids = request.FixedExpenseIds!.Distinct().ToArray();
        var statements = await context.FixedExpense.Where(f => ids.Contains(f.ID) && f.UserID == request.UserId)
            .ToListAsync(ct);
        if (statements.Count != ids.Length || statements.Any(f => !f.Active || f.RolledOverDate.HasValue
                || f.Amount <= 0 || !f.CreditCardAccountID.HasValue)
            || statements.Select(f => f.PaymentYearMonth).Distinct().Count() != 1)
            throw new ArgumentException("Los saldos seleccionados ya cambiaron. Actualizá el calendario antes de pagar.");
        var cardIds = statements.Select(f => f.CreditCardAccountID!.Value).ToArray();
        var cards = await context.Account.Where(a => cardIds.Contains(a.ID) && a.UserID == request.UserId
            && a.Type == AccountType.TarjetaCredito).ToListAsync(ct);
        var key = CreditCardAccountGroupHelper.GetKey(anchor);
        if (cards.Count != cardIds.Distinct().Count() || !cardIds.Contains(anchor.ID)
            || cards.Any(a => CreditCardAccountGroupHelper.GetKey(a) != key)
            || statements.Any(f => f.Currency is not ("ARS" or "USD")
                || f.Currency != cards.Single(a => a.ID == f.CreditCardAccountID).Currency))
            throw new ArgumentException("Los saldos deben pertenecer a la misma tarjeta y conservar su moneda.");
        var mep = statements.Any(f => f.Currency == "USD") ? await dolarService.GetDolarBolsaAsync() : 1m;
        if (mep <= 0) throw new InvalidOperationException("No se pudo obtener la cotización del dólar MEP.");
        if (statements.Any(f => f.Currency == "USD") && (!request.MepRate.HasValue || request.MepRate != mep))
            throw new ArgumentException("La cotización MEP cambió. Actualizá el calendario y revisá el total antes de confirmar el pago.");
        // Validate and allocate every leg before mutating tracked balances. One SaveChanges commits all legs.
        var ordered = statements.OrderBy(f => f.Currency == "ARS" ? 0 : 1).ThenBy(f => f.ID).ToList();
        var remaining = ordered.Sum(f => Math.Round(f.Amount * (f.Currency == "USD" ? mep : 1m), 2));
        var amount = request.Amount;
        if (amount > remaining + 0.01m)
            throw new ArgumentException($"El pago supera el saldo pendiente de ${remaining:N2}. Actualizá la cotización.");
        amount = Math.Min(amount, remaining);
        if (amount <= 0) throw new ArgumentException("No queda saldo pendiente para pagar.");
        decimal toAllocate = amount;
        var legs = new List<(SistemaGastos.Domain.Models.FixedExpense Statement, decimal Ars, decimal Native)>();
        foreach (var statement in ordered)
        {
            var rate = statement.Currency == "USD" ? mep : 1m;
            var value = Math.Round(statement.Amount * rate, 2);
            var ars = Math.Min(toAllocate, value);
            if (ars <= 0) continue;
            var native = ars == value ? statement.Amount : Math.Floor(ars / rate * 100m) / 100m;
            if (native <= 0) continue;
            ars = Math.Round(native * rate, 2);
            legs.Add((statement, ars, native));
            toAllocate -= ars;
        }
        amount = legs.Sum(x => x.Ars);
        if (amount <= 0) throw new ArgumentException("El importe no alcanza para abonar un centavo en la moneda del saldo.");
        var receipts = new List<Transaction>();
        foreach (var (statement, ars, native) in legs)
        {
            statement.Amount = Math.Max(0, statement.Amount - native);
            if (statement.Amount == 0) statement.LastGeneratedDate = request.PaymentDate.Date;
            else if (!statement.Name.StartsWith("Saldo restante", StringComparison.OrdinalIgnoreCase))
                statement.Name = $"Saldo restante - {statement.Name}";
            cards.Single(a => a.ID == statement.CreditCardAccountID).Balance += native;
            var receipt = new Transaction
            {
                AccountID = source.ID, Amount = ars, Date = request.PaymentDate.Date,
                CategoryID = statement.CategoryID, FixedExpenseID = statement.ID,
                Description = $"Pago TC unificada: {CreditCardAccountGroupHelper.GetDisplayName(cards)} · {statement.Currency}"
                    + (statement.Currency == "USD" ? $" {native:N2} · MEP ${mep:N2}" : "")
            };
            receipts.Add(receipt);
            context.Transaction.Add(receipt);
        }
        source.Balance -= amount;
        await context.SaveChangesAsync(ct);
        return new PaymentResultDto { TransactionID = receipts[0].ID, Amount = amount, AccountName = source.Name, PaymentDate = request.PaymentDate.Date,
            Message = $"Pago de ${amount:N2} registrado. Se aplicó primero al saldo ARS y luego al USD al dólar MEP, sin recargo impositivo." };
    }

    private async Task<SistemaGastos.Domain.Models.FixedExpense?> FindCreditCardExpenseAsync(
        PayCreditCardCommand request,
        CancellationToken cancellationToken)
    {
        if (request.FixedExpenseId.HasValue)
        {
            var selectedExpense = await context.FixedExpense
                .FirstOrDefaultAsync(f => f.ID == request.FixedExpenseId.Value
                                       && f.UserID == request.UserId
                                       && f.CreditCardAccountID == request.TcAccountId,
                    cancellationToken);

            if (selectedExpense != null)
                return selectedExpense;
        }

        var paymentMonth = request.PaymentDate.ToString("yyyy-MM");
        return await context.FixedExpense
            .Where(f => f.UserID == request.UserId
                     && f.CreditCardAccountID == request.TcAccountId
                     && (f.Active || f.PaymentYearMonth == paymentMonth)
                     && (!f.RolledOverDate.HasValue || f.PaymentYearMonth == paymentMonth)
                     && f.Amount > 0)
            .OrderBy(f => string.Compare(f.PaymentYearMonth, paymentMonth) > 0)
            .ThenBy(f => string.Compare(f.PaymentYearMonth, paymentMonth) > 0 ? f.PaymentYearMonth : "")
            .ThenByDescending(f => string.Compare(f.PaymentYearMonth, paymentMonth) <= 0 ? f.PaymentYearMonth : "")
            .ThenByDescending(f => f.ID)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
