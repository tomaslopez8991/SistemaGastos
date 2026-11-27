using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardFinancingCalculator
{
    public readonly record struct Result(decimal CarriedPrincipal, decimal Interest);

    public static void ReconcileUsdStatement(FixedExpense statement,
        decimal purchases, decimal paymentsArs, decimal dolarRate)
    {
        if (paymentsArs > 0 && dolarRate <= 0)
            throw new InvalidOperationException("No se pudo obtener la cotización para reconciliar el resumen USD.");
        // Conservar los pagos ya aplicados en moneda original cuando existe
        // composición: no reconvertirlos con una cotización más reciente.
        var oldGross = (statement.StatementPurchases ?? Math.Max(0,
            statement.Amount + (paymentsArs > 0 ? paymentsArs / dolarRate : 0) - statement.FinancedPrincipal))
            + statement.FinancedPrincipal;
        var paidNative = paymentsArs > 0 ? Math.Max(0, oldGross - statement.Amount) : 0;
        statement.Currency = "USD";
        statement.StatementPurchases = Math.Max(0, purchases);
        statement.FinancingInterest = statement.FinancingVat = statement.FinancingStampTax = 0;
        statement.Amount = Math.Max(0, statement.StatementPurchases.Value + statement.FinancedPrincipal - paidNative);
    }

    public static void ReconcileCarriedBalance(FixedExpense statement, Result previous,
        decimal paidOnStatement, decimal vatRate, decimal stampRate)
    {
        var vat = Math.Round(previous.Interest * vatRate / 100m, 2);
        var oldCharges = statement.FinancingInterest + statement.FinancingVat + statement.FinancingStampTax + (statement.StatementAdditionalCharges??0);
        var principal = statement.StatementPurchases.HasValue
            ? Math.Max(0, statement.StatementPurchases.Value + previous.CarriedPrincipal)
            : Math.Max(0, statement.Amount + paidOnStatement - oldCharges
                + previous.CarriedPrincipal - statement.FinancedPrincipal);
        var stamp = Math.Round((principal + previous.Interest + vat + (statement.StatementAdditionalCharges??0)) * stampRate / 100m, 2);
        statement.Amount = Math.Max(0, principal + previous.Interest + vat + stamp + (statement.StatementAdditionalCharges??0) - paidOnStatement);
        statement.FinancedPrincipal = previous.CarriedPrincipal;
        statement.FinancingInterest = previous.Interest;
        statement.FinancingVat = vat;
        statement.FinancingStampTax = stamp;
    }

    public static Result Calculate(
        FixedExpense statement,
        DateTime closingDate,
        decimal annualRate,
        IEnumerable<(DateTime Date, decimal Amount)> payments, bool paymentsCoverInterestFirst = false)
    {
        if (string.IsNullOrWhiteSpace(statement.PaymentYearMonth))
            return new(Math.Max(0m, statement.Amount), 0m);
        if (!DateTime.TryParseExact($"{statement.PaymentYearMonth}-01", "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var dueMonth))
            return new(Math.Max(0m, statement.Amount), 0m);

        var dueDate = statement.StatementDueDate?.Date ?? new DateTime(
            dueMonth.Year,
            dueMonth.Month,
            Math.Clamp(statement.PaymentDay, 1, DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)));
        var paymentList = payments
            .GroupBy(p => p.Date.Date)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        // Amount ya es el saldo después de TODOS los pagos registrados. Para
        // consultar una fecha anterior hay que devolver los pagos posteriores
        // al corte, aunque todavía no participen del período de interés.
        var carriedAtCutoff = Math.Max(0, statement.Amount + paymentList
            .Where(p => p.Key >= closingDate.Date).Sum(p => p.Value));
        if (closingDate <= dueDate || annualRate <= 0)
            return new(carriedAtCutoff, 0m);
        var outstanding = carriedAtCutoff + paymentList
            .Where(p => p.Key >= dueDate && p.Key < closingDate.Date).Sum(p => p.Value);
        var dailyRate = annualRate / 100m / 365m;
        decimal interest = 0m;

        for (var date = dueDate; date < closingDate && outstanding > 0; date = date.AddDays(1))
        {
            if (paymentList.TryGetValue(date, out var paid))
                outstanding = Math.Max(0m, outstanding - paid);
            // No capitalizar el interés ya incorporado en el resumen anterior.
            var paidInterest=paymentsCoverInterestFirst?Math.Min(statement.FinancingInterest,paymentList.Where(p=>p.Key<=date).Sum(p=>p.Value)):0;
            var unpaidBilledInterest=Math.Max(0,statement.FinancingInterest-paidInterest);
            interest += Math.Max(0, outstanding - unpaidBilledInterest) * dailyRate;
        }

        return new(carriedAtCutoff, Math.Round(interest, 2));
    }

    public static decimal Penalty(FixedExpense statement,DateTime through,decimal annualRate,IEnumerable<(DateTime Date,decimal Amount)> payments)
    {
        if(annualRate<=0 || !statement.StatementMinimumPayment.HasValue)return 0;
        var due=statement.StatementDueDate??CreditCardUsdPesificationHelper.DueDate(statement);
        decimal total=0;var list=payments.ToList();
        for(var day=due.Date.AddDays(1);day<through.Date;day=day.AddDays(1))
            total+=Math.Max(0,statement.StatementMinimumPayment.Value-list.Where(p=>p.Date.Date<=day).Sum(p=>p.Amount))*annualRate/100m/365m;
        return Math.Round(total,2);
    }

    /// <summary>
    /// Reconstruye el capital original del resumen. FixedExpense.Amount guarda el
    /// remanente y se reduce con cada pago; las transacciones vinculadas contienen
    /// lo ya abonado.
    /// </summary>
    public static decimal GetOriginalPrincipal(
        FixedExpense statement,
        IEnumerable<decimal> payments) =>
        Math.Max(0m, statement.Amount + payments.Sum());
}
