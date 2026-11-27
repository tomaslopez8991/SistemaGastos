using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardDueMonthHelper
{
    public static bool IsFirstPaymentDueInMonth(CreditCardTransaction transaction, DateTime targetMonth)
    {
        if (transaction.Account == null) return false;

        var dueMonth = CreditCardCycleHelper.GetDueMonth(transaction);

        return dueMonth.Year == targetMonth.Year && dueMonth.Month == targetMonth.Month;
    }
}
