using SistemaGastos.Application.DTOs;
using System.Text.Json;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardStatementDetailHelper
{
    public static CreditCardStatementDetailDto Build(Account card, FixedExpense statement, decimal paymentsArs,
        decimal? currentPurchases = null, FixedExpense? previous = null)
    {
        var purchases = statement.StatementPurchases ?? Math.Max(0, statement.Amount
            + (card.Currency == "ARS" ? paymentsArs : 0) - statement.FinancedPrincipal
            - statement.FinancingInterest - statement.FinancingVat - statement.FinancingStampTax - (statement.StatementAdditionalCharges??0));
        var gross = purchases + statement.FinancedPrincipal + statement.FinancingInterest
            + statement.FinancingVat + statement.FinancingStampTax + (statement.StatementAdditionalCharges??0);
        // USD receipts were debited in ARS at their own historical rates. Never divide them by today's MEP.
        var payments = card.Currency == "USD" ? Math.Max(0, gross - statement.Amount) : paymentsArs;
        var from = previous == null ? (DateTime?)null : CreditCardUsdPesificationHelper.DueDate(previous);
        var through = statement.StatementDueDate;
        List<CreditCardUsdPesificationHelper.Conversion> conversions;
        try { conversions = string.IsNullOrWhiteSpace(statement.UsdPesificationDetails) ? new()
            : JsonSerializer.Deserialize<List<CreditCardUsdPesificationHelper.Conversion>>(statement.UsdPesificationDetails) ?? new(); }
        catch (JsonException) { conversions = new(); } // Do not fabricate historical exchange rates from current quotes.
        return new()
        {
            AccountId = card.ID, AccountName = card.Name, StatementId = statement.ID, Currency = statement.Currency,
            PaymentYearMonth = statement.PaymentYearMonth, DueDate = through?.ToString("yyyy-MM-dd"),
            ClosingDate = statement.StatementClosingDate?.ToString("yyyy-MM-dd"),
            HasCapturedPurchases = statement.StatementPurchases.HasValue, Purchases = purchases,
            CurrentModulePurchases = currentPurchases,
            PurchaseDifference = currentPurchases.HasValue ? currentPurchases.Value - purchases : null,
            CarriedPrincipal = statement.FinancedPrincipal, ConvertedUsdPrincipal = statement.PesifiedUsdPrincipal,
            Interest = statement.FinancingInterest, ConvertedUsdInterest = statement.PesifiedUsdInterest,
            Vat = statement.FinancingVat, StampTax = statement.FinancingStampTax,
            ConvertedUsdVat = statement.PesifiedUsdVat, ConvertedUsdStampTax = statement.PesifiedUsdStampTax,
            StampBase = purchases + statement.FinancedPrincipal - statement.PesifiedUsdPrincipal
                + statement.FinancingInterest - statement.PesifiedUsdInterest
                + statement.FinancingVat - statement.PesifiedUsdVat,
            UsdConversions = conversions.Select(x => new CreditCardUsdConversionDetailDto(x.DueDate.ToString("yyyy-MM-dd"),
                x.UsdAmount, x.ExchangeRate, x.PrincipalArs, x.InterestArs, x.VatArs, x.StampArs)).ToList(),
            PenaltyInterest = statement.StatementPenaltyInterest ?? 0,
            AdditionalCharges = statement.StatementAdditionalCharges ?? 0,
            MinimumBreakdown = CreditCardMinimumHelper.Read(statement) ?? (card.Currency=="ARS" && card.CreditCardConfiguration.UseComponentMinimum
                ? CreditCardMinimumHelper.Calculate(card.CreditCardConfiguration,statement,previous,previous==null?0:Math.Max(0,CreditCardMinimumHelper.Gross(previous,0)-previous.Amount)) : null),
            MinimumPayment = statement.StatementMinimumPayment,
            MinimumEstimatedPercentage = statement.StatementMinimumEstimatedPercentage,
            RemainingMinimumPayment = statement.StatementMinimumPayment.HasValue
                ? Math.Clamp(statement.StatementMinimumPayment.Value - payments, 0, Math.Max(0, statement.Amount)) : null,
            GrossTotal = gross, Payments = payments, CashPaymentsArs = paymentsArs,
            Remaining = statement.Amount, CompositionDifference = statement.Amount - Math.Max(0, gross - payments),
            AnnualRate = card.Currency == "USD" ? 0 : statement.StatementAnnualRate ?? card.CreditCardFinancingAnnualRate,
            VatRate = statement.StatementVatRate ?? card.CreditCardFinancingVatRate,
            StampRate = card.Currency == "USD" ? 0 : statement.StatementStampRate ?? card.CreditCardStampTaxRate,
            InterestFrom = from?.ToString("yyyy-MM-dd"), InterestThrough = through?.ToString("yyyy-MM-dd"),
            InterestDays = from.HasValue && through.HasValue ? Math.Max(0, (through.Value.Date - from.Value.Date).Days) : 0
        };
    }
}
