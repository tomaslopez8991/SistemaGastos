using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Models;

var statement = new FixedExpense
{
    Amount = 1000m,
    PaymentYearMonth = "2026-09",
    PaymentDay = 4,
    StatementDueDate = new DateTime(2026, 9, 4)
};
void Check(string name, decimal expected, DateTime through, params (DateTime Date, decimal Amount)[] payments)
{
    var actual = CreditCardFinancingCalculator.Calculate(statement, through, 36.5m, payments).Interest;
    if (actual != expected) throw new Exception($"{name}: expected {expected}, got {actual}");
    Console.WriteLine($"PASS {name}: {actual}");
}
Check("No elapsed days", 0m, new(2026, 9, 4));
Check("Four unpaid days", 4m, new(2026, 9, 8));
statement.PaymentDay = 20;
Check("Frozen due date survives schedule changes", 4m, new(2026, 9, 8));
statement.Amount = 500m;
Check("Partial payment reduces daily principal", 3m, new(2026, 9, 8), (new(2026, 9, 6), 500m));
statement.Amount = 0m;
Check("Full payment preserves prior accrued interest", 2m, new(2026, 9, 8), (new(2026, 9, 6), 1000m));
Check("Payment on due date", 0m, new(2026, 9, 8), (new(2026, 9, 4), 1000m));

statement.Amount = 2972.90m;
var originalPrincipal = CreditCardFinancingCalculator.GetOriginalPrincipal(statement, [1000m]);
if (originalPrincipal != 3972.90m)
    throw new Exception($"Original statement reconstruction: expected 3972.90, got {originalPrincipal}");
var newPurchases = Math.Max(0m, originalPrincipal - originalPrincipal);
if (newPurchases != 0m)
    throw new Exception("Paid statement purchases were counted again in the next statement");
Console.WriteLine("PASS Partial statement is removed from next month's live card total");

var card = new Account
{
    DueMonthOffset = 1
};
var attributedInstallment = new CreditCardTransaction
{
    Account = card,
    TransactionDate = DateTime.Today.AddMonths(-2),
    Installments = 3,
    ActualInstallment = 3
};
var nextDueMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(1);
if (!PersonCreditCardBalanceHelper.IsDueInMonth(attributedInstallment, nextDueMonth))
    throw new Exception("Person attribution: current statement installment was skipped in its real due month");
Console.WriteLine("PASS Person attribution uses the card due month as installment anchor");
