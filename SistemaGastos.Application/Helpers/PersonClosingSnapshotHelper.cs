using System.Text.Json;
using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Helpers;

public static class PersonClosingSnapshotHelper
{
    public static bool Consolidate(FixedIncome snapshot, string statementMonth, DateTime closing,
        decimal gross, PersonDiscountHelper.Discount discount, decimal actualReceipts,
        IEnumerable<int> transactionIds)
    {
        if (snapshot.StatementClosingDate.HasValue || snapshot.LastGeneratedDate.HasValue
            || snapshot.ReceivedAmount > 0 || actualReceipts > 0) return false;
        if (snapshot.StatementYearMonth != null && snapshot.StatementYearMonth != statementMonth) return false;
        snapshot.StatementConsolidationDetails = JsonSerializer.Serialize(new {
            PreviousAmount = snapshot.Amount, PreviousGross = snapshot.PersonDiscountGrossAmount,
            PreviousDiscount = snapshot.PersonDiscountAmount, PreviousStatementMonth = snapshot.StatementYearMonth,
            StatementMonth = statementMonth, ClosingDate = closing.Date, Gross = gross, Discount = discount.Amount,
            IncludedCardTransactionIds = transactionIds.ToArray() });
        snapshot.StatementYearMonth = statementMonth;
        PersonDiscountHelper.ConfigureSnapshot(snapshot, gross, discount);
        snapshot.StatementClosingDate = closing.Date;
        return true;
    }
}
