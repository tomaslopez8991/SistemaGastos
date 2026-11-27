using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardCycleHelper
{
    public static DateTime GetStatementMonth(CreditCardTransaction transaction)
    {
        if (transaction.Account is null)
            throw new InvalidOperationException("La transacción debe incluir su cuenta de tarjeta.");

        var purchaseMonth = MonthStart(transaction.TransactionDate);
        var afterClosing = transaction.Account.ClosingDay.HasValue
            && transaction.TransactionDate.Day > transaction.Account.ClosingDay.Value;

        return purchaseMonth.AddMonths(afterClosing ? 1 : 0);
    }

    public static DateTime GetDueMonth(CreditCardTransaction transaction) =>
        GetStatementMonth(transaction).AddMonths(transaction.Account?.DueMonthOffset ?? 1);

    public static DateTime MonthStart(DateTime date) => new(date.Year, date.Month, 1);

    public static int MonthDiff(DateTime from, DateTime to) =>
        (to.Year - from.Year) * 12 + to.Month - from.Month;
}
