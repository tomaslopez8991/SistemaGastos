using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class PersonCreditCardBalanceHelper
{
    public static bool ShouldInclude(
        CreditCardTransaction transaction,
        DateTime targetMonth,
        DateTime? fullCollectionCutoff,
        IEnumerable<DateTime> individualCollectionDates,
        bool includeFinalInstallments = true)
    {
        var collectionDates = individualCollectionDates.ToList();
        var recurring = transaction.Fixed || (transaction.Installments ?? 1) > 1;
        var collectionMonth = CollectionMonth(transaction, targetMonth);

        if (!IsDueInMonth(transaction, targetMonth)
            || (!includeFinalInstallments && IsFinalInstallmentInMonth(transaction, targetMonth)))
            return false;

        if (recurring)
        {
            // An individual payment settles only that month's installment or
            // recurring charge; it must not erase future months.
            if (collectionDates.Any(date => SameMonth(date, collectionMonth)))
                return false;

            if (!fullCollectionCutoff.HasValue)
                return true;

            var recurringCutoffMonth = new DateTime(
                fullCollectionCutoff.Value.Year,
                fullCollectionCutoff.Value.Month,
                1);
            var recurringDueMonth = collectionMonth;

            // A full collection closes every installment/cargo already present
            // in that cycle. Future cycles remain payable, and a genuinely new
            // recurring item created after collection still belongs to the month.
            return recurringDueMonth > recurringCutoffMonth
                || transaction.TransactionDate > fullCollectionCutoff.Value;
        }

        if (collectionDates.Count > 0)
            return false;

        if (!fullCollectionCutoff.HasValue)
            return true;

        // A full collection settles the statement that was due at that time.
        // It must not discard a purchase from the next statement merely because
        // the purchase date precedes the day on which the previous cycle was collected.
        var cutoffMonth = new DateTime(
            fullCollectionCutoff.Value.Year,
            fullCollectionCutoff.Value.Month,
            1);
        var dueMonth = collectionMonth;
        return dueMonth > cutoffMonth || transaction.TransactionDate > fullCollectionCutoff.Value;
    }

    public static bool IsDueInMonth(CreditCardTransaction transaction, DateTime targetMonth)
    {
        if (transaction.Account == null) return false;

        // Las cuentas de personas siguen el mes del resumen, no el mes en que
        // vence la tarjeta. Aplicar DueMonthOffset acá desplazaba todo un mes.
        var firstStatementMonth = CreditCardCycleHelper.GetStatementMonth(transaction);
        var normalizedTargetMonth = new DateTime(targetMonth.Year, targetMonth.Month, 1);
        if (normalizedTargetMonth < firstStatementMonth) return false;

        if (transaction.Fixed && (transaction.Installments ?? 1) <= 1)
            return true;

        var installments = transaction.Installments ?? 1;
        if (installments <= 1)
            return normalizedTargetMonth == firstStatementMonth;

        // ActualInstallment representa la cuota visible en el resumen actual.
        // Para personas se ancla al ciclo de resumen, sin el desfase de pago.
        var currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var installmentInTargetMonth = (transaction.ActualInstallment ?? 1)
            + CreditCardCycleHelper.MonthDiff(currentMonth, normalizedTargetMonth);

        return installmentInTargetMonth >= 1 && installmentInTargetMonth <= installments;
    }

    public static int CollectionOffset(IEnumerable<CreditCardTransaction> transactions) => transactions
        .Select(t => Math.Clamp(t.Account?.DueMonthOffset ?? 1, 0, 12)).DefaultIfEmpty(0).Max();

    public static DateTime CollectionMonth(CreditCardTransaction transaction, DateTime statementMonth) =>
        CreditCardCycleHelper.MonthStart(statementMonth).AddMonths(Math.Clamp(transaction.Account?.DueMonthOffset ?? 1, 0, 12));

    public static DateTime CollectionEffectiveDate(DateTime actualDate, string? collectionYearMonth)
    {
        if (!DateTime.TryParseExact(collectionYearMonth + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var period)) return actualDate;
        return period.AddDays(Math.Min(actualDate.Day, DateTime.DaysInMonth(period.Year, period.Month)) - 1).Add(actualDate.TimeOfDay);
    }

    public static int InstallmentInMonth(CreditCardTransaction transaction, DateTime targetMonth) =>
        (transaction.ActualInstallment ?? 1) + CreditCardCycleHelper.MonthDiff(
            new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
            new DateTime(targetMonth.Year, targetMonth.Month, 1));

    public static bool IsFinalInstallmentInMonth(CreditCardTransaction transaction, DateTime targetMonth) =>
        (transaction.Installments ?? 1) > 1 && IsDueInMonth(transaction, targetMonth)
        && InstallmentInMonth(transaction, targetMonth) == transaction.Installments;

    private static bool SameMonth(DateTime left, DateTime right) =>
        left.Year == right.Year && left.Month == right.Month;
}
