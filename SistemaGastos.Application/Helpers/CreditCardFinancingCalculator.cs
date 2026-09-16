using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardFinancingCalculator
{
    public readonly record struct Result(decimal CarriedPrincipal, decimal Interest);

    public static Result Calculate(
        FixedExpense statement,
        DateTime closingDate,
        decimal annualRate,
        IEnumerable<(DateTime Date, decimal Amount)> payments)
    {
        if (annualRate <= 0 || string.IsNullOrWhiteSpace(statement.PaymentYearMonth))
            return new(Math.Max(0m, statement.Amount), 0m);
        if (!DateTime.TryParseExact($"{statement.PaymentYearMonth}-01", "yyyy-MM-dd", null,
                System.Globalization.DateTimeStyles.None, out var dueMonth))
            return new(Math.Max(0m, statement.Amount), 0m);

        var dueDate = statement.StatementDueDate?.Date ?? new DateTime(
            dueMonth.Year,
            dueMonth.Month,
            Math.Clamp(statement.PaymentDay, 1, DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)));
        if (closingDate <= dueDate)
            return new(Math.Max(0m, statement.Amount), 0m);

        var paymentList = payments
            .GroupBy(p => p.Date.Date)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var outstanding = statement.Amount + paymentList
            .Where(p => p.Key >= dueDate && p.Key < closingDate)
            .Sum(p => p.Value);
        var dailyRate = annualRate / 100m / 365m;
        decimal interest = 0m;

        for (var date = dueDate; date < closingDate && outstanding > 0; date = date.AddDays(1))
        {
            if (paymentList.TryGetValue(date, out var paid))
                outstanding = Math.Max(0m, outstanding - paid);
            interest += outstanding * dailyRate;
        }

        return new(Math.Max(0m, statement.Amount), Math.Round(interest, 2));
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
