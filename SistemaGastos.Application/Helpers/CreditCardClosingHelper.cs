using System.Text.Json;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardClosingHelper
{
    public static void Consolidate(Account card, FixedExpense statement, DateTime closing, DateTime due,
        decimal purchases, FixedExpense? previous, IEnumerable<(DateTime Date, decimal Amount)> previousPayments,
        decimal currentPaymentsArs)
    {
        if (statement.StatementClosingDate.HasValue || statement.LastGeneratedDate.HasValue) return;
        if (CreditCardProjectionHelper.HasManualStatementAmount(statement))
        {
            statement.StatementClosingDate = closing.Date;
            statement.StatementDueDate ??= due.Date;
            return;
        }
        var oldGross = (statement.StatementPurchases ?? statement.Amount) + statement.FinancedPrincipal
            + statement.FinancingInterest + statement.FinancingVat + statement.FinancingStampTax + (statement.StatementAdditionalCharges??0);
        var paidNative = card.Currency == "USD" ? Math.Max(0, oldGross - statement.Amount) : currentPaymentsArs;
        var audit = JsonSerializer.Serialize(new { PreviousAmount = statement.Amount,
            PreviousPurchases = statement.StatementPurchases, PreviousDueDate = statement.StatementDueDate,
            PreviousPrincipal = statement.FinancedPrincipal, PreviousInterest = statement.FinancingInterest,
            PreviousVat = statement.FinancingVat, PreviousStamp = statement.FinancingStampTax,
            PreviousUsdAudit = statement.UsdPesificationDetails,
            ClosingDate = closing, DueDate = due, Purchases = purchases, AppliedPayments = paidNative });
        statement.StatementAnnualRate ??= CreditCardProjectionHelper.EffectiveAnnualRate(card);
        statement.StatementVatRate ??= card.CreditCardFinancingVatRate;
        statement.StatementStampRate ??= card.CreditCardStampTaxRate;
        statement.StatementPurchases = purchases;
        statement.StatementDueDate = due;
        statement.PaymentDay = due.Day;
        var followingClosing = new DateTime(due.Year, due.Month,
            Math.Clamp(card.ClosingDay ?? closing.Day, 1, DateTime.DaysInMonth(due.Year, due.Month)));
        if (followingClosing <= due) followingClosing = followingClosing.AddMonths(1);
        statement.FinancingClosingDate = followingClosing;
        if (card.Currency == "USD")
        {
            statement.FinancedPrincipal = previous == null ? 0 : Math.Max(0, previous.Amount);
            statement.FinancingInterest = statement.FinancingVat = statement.FinancingStampTax = 0;
            statement.Amount = Math.Max(0, purchases + statement.FinancedPrincipal - paidNative);
        }
        else
        {
            var financing = previous == null ? new CreditCardFinancingCalculator.Result(0, 0)
                : CreditCardFinancingCalculator.Calculate(previous, due, statement.StatementAnnualRate.Value, previousPayments, card.CreditCardConfiguration.UseComponentMinimum);
            var penalty=previous==null?0:CreditCardFinancingCalculator.Penalty(previous,due,card.CreditCardConfiguration.PenaltyAnnualRate,previousPayments);
            statement.StatementPenaltyInterest=penalty;
            financing=financing with{Interest=financing.Interest+penalty};
            // Recalculate only the charges for the already pesified USD principal, keeping its maturity FX fixed.
            var converted = string.IsNullOrWhiteSpace(statement.UsdPesificationDetails)
                ? new List<CreditCardUsdPesificationHelper.Conversion>()
                : JsonSerializer.Deserialize<List<CreditCardUsdPesificationHelper.Conversion>>(statement.UsdPesificationDetails!)!;
            if (statement.PesifiedUsdPrincipal > 0 && converted.Count == 0)
                throw new InvalidOperationException("Falta la auditoría USD para consolidar este resumen sin inventar cotizaciones.");
            converted = converted.Select(x =>
            {
                var interest = Math.Round(x.PrincipalArs * statement.StatementAnnualRate.Value / 100m
                    * Math.Max(0, (due.Date - x.DueDate.Date).Days) / 365m, 2);
                var vat = Math.Round(interest * statement.StatementVatRate.Value / 100m, 2);
                var stamp = Math.Round((x.PrincipalArs + interest + vat) * statement.StatementStampRate.Value / 100m, 2);
                return x with { InterestArs = interest, VatArs = vat, StampArs = stamp };
            }).ToList();
            statement.PesifiedUsdPrincipal = converted.Sum(x => x.PrincipalArs);
            statement.PesifiedUsdInterest = converted.Sum(x => x.InterestArs);
            statement.PesifiedUsdVat = converted.Sum(x => x.VatArs);
            statement.PesifiedUsdStampTax = converted.Sum(x => x.StampArs);
            CreditCardFinancingCalculator.ReconcileCarriedBalance(statement, financing, 0,
                statement.StatementVatRate.Value, statement.StatementStampRate.Value);
            // The base reconciliation includes only ARS; attach the frozen USD principal once.
            statement.FinancedPrincipal += statement.PesifiedUsdPrincipal;
            statement.FinancingInterest += statement.PesifiedUsdInterest;
            statement.FinancingVat += statement.PesifiedUsdVat;
            statement.FinancingStampTax += statement.PesifiedUsdStampTax;
            statement.Amount = Math.Max(0, statement.Amount + statement.PesifiedUsdPrincipal + statement.PesifiedUsdInterest
                + statement.PesifiedUsdVat + statement.PesifiedUsdStampTax - paidNative);
            statement.UsdPesificationDetails = converted.Count == 0 ? null : JsonSerializer.Serialize(converted);
        }
        statement.StatementClosingDate = closing.Date;
        statement.StatementConsolidationDetails = audit;
    }
}
