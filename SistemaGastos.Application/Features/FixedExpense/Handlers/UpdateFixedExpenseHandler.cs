using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class UpdateFixedExpenseHandler(IApplicationDbContext context)
    : IRequestHandler<UpdateFixedExpenseCommand, bool>
{
    public async Task<bool> Handle(UpdateFixedExpenseCommand request, CancellationToken cancellationToken)
    {
        await SistemaGastos.Application.Helpers.OwnershipGuard.LinksAsync(context, request.UserID, request.AccountID, request.CategoryID, request.PersonID, cancellationToken);
        var expense = await context.FixedExpense
            .Include(x => x.Loan)
            .FirstOrDefaultAsync(x => x.ID == request.ID && x.UserID == request.UserID, cancellationToken);

        if (expense == null)
            return false;

        if (InterestExpenseHelper.IsLiveAccrual(expense, DateTime.Today))
            throw new InvalidOperationException("El interés del mes en curso todavía se calcula diariamente y no puede editarse.");

        if (expense.CreditCardAccountID.HasValue && expense.Currency != request.Currency)
            throw new InvalidOperationException("Conservá la moneda original del resumen y editá su importe.");
        var monthlyEdit = (request.Year.HasValue || request.Month.HasValue) && !expense.CreditCardAccountID.HasValue;
        var monthlyAmount = request.Amount;
        var monthlyDay = request.PaymentDay;
        if (monthlyEdit)
        {
            if (request.Year is not >= 1 or > 9999 || request.Month is not >= 1 or > 12 || request.Amount <= 0)
                throw new InvalidOperationException("Mes o importe inválido.");
            if (expense.Currency != request.Currency)
                throw new InvalidOperationException("Para cambiar la moneda editá la configuración general del registro.");
            request = request with { Amount = expense.Amount, PaymentDay = expense.PaymentDay };
        }

        var statementAmountChanged = expense.Amount != request.Amount;
        var originalPendingAmount = expense.Amount;

        await LoanProjectionHelper.ConfigureFixedExpenseAsync(context, expense, request.LoanTerms,
            request.Amount, request.Name, request.Currency, request.AccountID, request.CategoryID, request.StartDate,
            request.PaymentDay, request.DistributionEndDay, request.PersonID, cancellationToken);
        // Validate the loan's original schedule before persisting this month's date/amount override.
        if (monthlyEdit)
            await MonthlyProjectionHelper.SaveAsync(context, request.UserID, "GastoFijo", expense.ID,
                request.Year!.Value, request.Month!.Value, expense.PaymentDay, monthlyDay, monthlyAmount, cancellationToken);

        // ✅ AUDITORÍA: Detectar cambio de precio
        if (expense.Amount != request.Amount)
        {
            var historyEntry = new FixedExpenseHistory
            {
                FixedExpenseID = expense.ID,
                OldAmount = expense.Amount,
                NewAmount = request.Amount,
                ChangeDate = DateTime.UtcNow
            };

            await context.FixedExpenseHistory.AddAsync(historyEntry, cancellationToken);
        }

        var paidNativeUsd = expense.Currency == "USD"
            ? Math.Max(0m, (expense.StatementPurchases ?? expense.Amount)
                + expense.FinancedPrincipal - expense.Amount) : 0m;

        // Actualizar campos
        expense.Name = request.Name;
        expense.Amount = request.Amount;
        expense.Currency = request.Currency;
        expense.AccountID = request.AccountID;
        expense.CategoryID = request.CategoryID;
        expense.PaymentDay = request.PaymentDay;
        expense.LogoUrl = request.LogoUrl;
        expense.PersonID = request.PersonID;
        expense.PersonPercentage = request.PersonID.HasValue ? (request.PersonPercentage ?? 100m) : null;
        expense.StartDate = request.StartDate;
        expense.DistributionEndDay = request.DistributionEndDay;
        expense.ExcludedDays = request.ExcludedDays;
        if (expense.CreditCardAccountID.HasValue)
        {
            // Mantener la composición coherente con una corrección explícita del
            // saldo pendiente; los pagos vinculados no se eliminan.
            var paid = await context.Transaction.Where(t => t.FixedExpenseID == expense.ID)
                .SumAsync(t => t.Amount, cancellationToken);
            if (expense.Currency == "USD")
            {
                // No reconvertir pagos históricos a una cotización nueva.
                paid = paidNativeUsd;
            }
            expense.StatementPurchases = Math.Max(0m, request.Amount + paid
                - expense.FinancedPrincipal - expense.FinancingInterest
                - expense.FinancingVat - expense.FinancingStampTax - (expense.StatementAdditionalCharges??0));
            if (statementAmountChanged)
            {
                JsonObject audit;
                try { audit = JsonNode.Parse(expense.StatementConsolidationDetails ?? "{}") as JsonObject ?? new(); }
                catch (JsonException) { audit = new() { ["PreviousConsolidationRaw"] = expense.StatementConsolidationDetails }; }
                audit["ManualAmountCorrection"] = true;
                audit["PreviousPendingAmountBeforeLastEdit"] = originalPendingAmount;
                audit["CorrectedPendingAmount"] = request.Amount;
                audit["CorrectedAtUtc"] = DateTime.UtcNow;
                expense.StatementConsolidationDetails = audit.ToJsonString();
                if (expense.StatementMinimumEstimatedPercentage.HasValue) {
                    var configuredCard=await context.Account.FirstOrDefaultAsync(a=>a.ID==expense.CreditCardAccountID,cancellationToken);
                    if(configuredCard?.CreditCardConfiguration.UseComponentMinimum==true) {
                        expense.StatementMinimumPayment=null;
                        CreditCardMinimumHelper.Estimate(configuredCard,expense,null,0,CreditCardMinimumHelper.Read(expense)?.Purchases);
                    } else expense.StatementMinimumPayment = Math.Round((request.Amount + paid)
                        * expense.StatementMinimumEstimatedPercentage.Value / 100m, 2);
                }
            }
            if (expense.StatementDueDate.HasValue)
                expense.StatementDueDate = new DateTime(expense.StatementDueDate.Value.Year,
                    expense.StatementDueDate.Value.Month, Math.Clamp(request.PaymentDay, 1,
                        DateTime.DaysInMonth(expense.StatementDueDate.Value.Year, expense.StatementDueDate.Value.Month)));
        }

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
