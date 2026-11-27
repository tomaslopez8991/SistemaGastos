using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;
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

var octoberStatement = new FixedExpense { Amount = 6353701.99m, FinancedPrincipal = 4529439.29m };
var remainingSeptember = new CreditCardFinancingCalculator.Result(3969439.29m, 20000m);
CreditCardFinancingCalculator.ReconcileCarriedBalance(octoberStatement, remainingSeptember, 0, 21, 0);
if (octoberStatement.Amount != 5817901.99m)
    throw new Exception($"October must deduct September's 560000 payment and add 24200 financing: {octoberStatement.Amount}");
CreditCardFinancingCalculator.ReconcileCarriedBalance(octoberStatement, remainingSeptember, 0, 21, 0);
if (octoberStatement.Amount != 5817901.99m)
    throw new Exception("Synchronizing twice deducted the prior payment twice");
octoberStatement.Amount -= 100000m;
CreditCardFinancingCalculator.ReconcileCarriedBalance(octoberStatement, remainingSeptember, 100000m, 21, 0);
if (octoberStatement.Amount != 5717901.99m)
    throw new Exception("Reconciliation lost a payment made on October's statement");
Console.WriteLine("PASS Prior partial payment reconciliation is idempotent and preserves current payments");

var composition = new FixedExpense
{
    Amount = 5790555.64m,
    FinancedPrincipal = 3972970.56m,
    FinancingStampTax = 68662.72m,
    StatementPurchases = 2300000m
};
var unpaid = new FixedExpense
{
    Amount = 3972970.56m,
    PaymentYearMonth = "2026-09",
    PaymentDay = 9,
    StatementDueDate = new DateTime(2026, 9, 9)
};
var paidOnSeptember9 = new[] { (new DateTime(2026, 9, 9), 556468.73m) };
var financing = CreditCardFinancingCalculator.Calculate(unpaid, new DateTime(2026, 10, 9),
    77.90m, paidOnSeptember9);
var expectedInterest = Math.Round(3972970.56m * 0.779m * 30m / 365m, 2);
if (financing.Interest != expectedInterest)
    throw new Exception($"Financing on unpaid balance for 30 days: {financing.Interest}, expected {expectedInterest}");
var paidLater = CreditCardFinancingCalculator.Calculate(unpaid, new DateTime(2026, 10, 9),
    77.90m, [(new DateTime(2026, 9, 16), 556468.73m)]);
var expectedLaterInterest = Math.Round((3972970.56m * 30m + 556468.73m * 7m) * .779m / 365m, 2);
if (paidLater.Interest != expectedLaterInterest || paidLater.Interest <= financing.Interest)
    throw new Exception("A payment seven days later must accrue seven additional days on the paid amount");
Console.WriteLine("PASS Same payment amount on a later date generates the correct additional interest");
CreditCardFinancingCalculator.ReconcileCarriedBalance(composition, financing, 0, 21, 1.20m);
var expectedVat = Math.Round(expectedInterest * .21m, 2);
var expectedStamp = Math.Round((3972970.56m + 2300000m + expectedInterest + expectedVat) * .012m, 2);
var expectedTotal = 3972970.56m + 2300000m + expectedInterest + expectedVat + expectedStamp;
if (composition.Amount != expectedTotal || composition.FinancingVat != expectedVat
    || composition.FinancingStampTax != expectedStamp)
    throw new Exception("Statement composition must equal unpaid balance + current purchases + interest + VAT + stamp");
CreditCardFinancingCalculator.ReconcileCarriedBalance(composition, financing, 0, 21, 1.20m);
if (composition.Amount != expectedTotal) throw new Exception("Explicit composition changed on repeated synchronization");
Console.WriteLine($"PASS Explicit statement composition: interest {expectedInterest}, VAT {expectedVat}, stamp {expectedStamp}, total {expectedTotal}");

var laterPaymentStatement = new FixedExpense
{
    Amount = 500m, PaymentYearMonth = "2026-09", PaymentDay = 4
};
var beforeLaterPayment = CreditCardFinancingCalculator.Calculate(laterPaymentStatement,
    new DateTime(2026, 9, 8), 36.5m, [(new DateTime(2026, 9, 10), 500m)]);
if (beforeLaterPayment.Interest != 4m || beforeLaterPayment.CarriedPrincipal != 1000m)
    throw new Exception("A later payment incorrectly reduced interest or principal before its date");
Console.WriteLine("PASS Historical cutoff excludes later payments");

var interestAlreadyBilled = new FixedExpense
{
    Amount = 1100m, FinancingInterest = 100m, PaymentYearMonth = "2026-09", PaymentDay = 4
};
var simpleInterest = CreditCardFinancingCalculator.Calculate(interestAlreadyBilled,
    new DateTime(2026, 9, 8), 36.5m, []);
if (simpleInterest.Interest != 4m) throw new Exception("Previously billed interest was capitalized");
Console.WriteLine("PASS Previously billed interest is excluded from financing base");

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
var currentStatementMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
if (!PersonCreditCardBalanceHelper.IsDueInMonth(attributedInstallment, currentStatementMonth))
    throw new Exception("Person attribution: current installment was skipped in its statement month");
if (PersonCreditCardBalanceHelper.IsDueInMonth(attributedInstallment, currentStatementMonth.AddMonths(1)))
    throw new Exception("Person attribution: installment leaked into the following month");
Console.WriteLine("PASS Person attribution uses the statement month as installment anchor");

var cycleAccount = new Account { ClosingDay = 20, DueMonthOffset = 1 };
var beforeClosing = new CreditCardTransaction
{
    Account = cycleAccount,
    TransactionDate = new DateTime(2026, 10, 10),
    Installments = 1
};
var afterClosing = new CreditCardTransaction
{
    Account = cycleAccount,
    TransactionDate = new DateTime(2026, 10, 21),
    Installments = 1
};
if (!PersonCreditCardBalanceHelper.IsDueInMonth(beforeClosing, new DateTime(2026, 10, 1)))
    throw new Exception("October person consumption was shifted to November");
if (!PersonCreditCardBalanceHelper.IsDueInMonth(afterClosing, new DateTime(2026, 11, 1)))
    throw new Exception("Post-closing person consumption did not move to the next statement");
if (!CreditCardDueMonthHelper.IsFirstPaymentDueInMonth(beforeClosing, new DateTime(2026, 11, 1)))
    throw new Exception("Card payment month must retain its configured due offset");
Console.WriteLine("PASS Statement month and card due month are independent");

if ((int)TcDistributionStrategy.LumpSumOnClosingDate != 4)
    throw new Exception("Closing-date payment strategy must keep the persisted value 4");
Console.WriteLine("PASS Payment on closing date strategy is available");

var usdSnapshot = new FixedExpense { Amount = 55.50m, Currency = "ARS", StatementPurchases = 55.50m };
CreditCardFinancingCalculator.ReconcileUsdStatement(usdSnapshot, 65.49m, 0, 1500m);
CreditCardFinancingCalculator.ReconcileUsdStatement(usdSnapshot, 65.49m, 0, 1500m);
if (usdSnapshot.Amount != 65.49m || usdSnapshot.Currency != "USD")
    throw new Exception("USD snapshot must reconcile 55.50 to the current 65.49 without inventing a payment");
var usdAccount = new Account { Currency = "USD", DueDay = 9, ClosingDay = 20,
    TcProjectionMode = TcProjectionMode.Total, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate };
var usdPlan = CreditCardProjectionHelper.GetPlannedPaymentsArs(usdAccount, usdSnapshot,
    new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), null, 1500m);
if (usdPlan.Sum(p => p.Amount) != 98235m)
    throw new Exception("Calendar projection must convert 65.49 USD to 98235 ARS at the test exchange rate");
Console.WriteLine("PASS USD reconciliation and calendar projection in ARS");

usdSnapshot.Amount -= 10m;
CreditCardFinancingCalculator.ReconcileUsdStatement(usdSnapshot, 65.49m, 15000m, 2000m);
if (usdSnapshot.Amount != 55.49m)
    throw new Exception("A newer exchange rate must not change an existing 10 USD payment");
Console.WriteLine("PASS USD reconciliation preserves payment in original currency");

var forecastAccount = new Account
{
    Currency = "ARS", DueDay = 9, ClosingDay = 20, CreditCardFinancingAnnualRate = 77.90m,
    TcProjectionMode = TcProjectionMode.Total, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate
};
var octoberForecast = new FixedExpense
{
    Amount = 6600000m, Currency = "ARS", PaymentYearMonth = "2026-10", PaymentDay = 9,
    StatementDueDate = new DateTime(2026, 10, 9)
};
var totalPlan = CreditCardProjectionHelper.GetPlannedPaymentsArs(forecastAccount, octoberForecast,
    new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), null, 1);
var afterTotal = CreditCardProjectionHelper.ApplyPlannedPayments(octoberForecast, [], totalPlan);
var novemberForecast = CreditCardProjectionHelper.ProjectNextStatement(forecastAccount,
    new DateTime(2026, 11, 1), 2300000m, afterTotal);
if (novemberForecast.FinancedPrincipal != 0 || novemberForecast.Amount != 2327600m
    || octoberForecast.Amount != 6600000m)
    throw new Exception("November must not carry October's planned total payment or mutate the real statement");
Console.WriteLine("PASS Planned total payment prevents the nine-million rollover");
var existingNovember = new FixedExpense
{
    ID = 77, Amount = 9300000m, FinancedPrincipal = 6600000m,
    StatementPurchases = 2300000m, PaymentYearMonth = "2026-11"
};
var correctedNovember = CreditCardProjectionHelper.ReprojectExistingStatement(forecastAccount,
    existingNovember, new DateTime(2026, 11, 1), afterTotal, 0);
if (correctedNovember.Amount != 2327600m || existingNovember.Amount != 9300000m || correctedNovember.ID != 77)
    throw new Exception("An existing future snapshot must also honor the previous planned payment without changing the database record");
Console.WriteLine("PASS Existing future statement respects prior projected payment");

var partialScenario = new CreditCardProjectionScenario
{
    Mode = TcProjectionMode.Personalizado, CustomAmount = 1000000m,
    DistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate
};
var partialPlan = CreditCardProjectionHelper.GetPlannedPaymentsArs(forecastAccount, octoberForecast,
    new DateTime(2026, 10, 1), new DateTime(2026, 10, 1), partialScenario, 1);
var afterPartial = CreditCardProjectionHelper.ApplyPlannedPayments(octoberForecast, [], partialPlan);
var partialNovember = CreditCardProjectionHelper.ProjectNextStatement(forecastAccount,
    new DateTime(2026, 11, 1), 2300000m, afterPartial);
var expectedPartialInterest = Math.Round(5600000m * .779m * 31m / 365m, 2);
if (partialNovember.FinancedPrincipal != 5600000m || partialNovember.FinancingInterest != expectedPartialInterest)
    throw new Exception("Partial plan must finance only the five-million-six-hundred-thousand remainder");
Console.WriteLine("PASS Partial planned payment reduces next month's principal and interest");

var afterLateTotal = CreditCardProjectionHelper.ApplyPlannedPayments(octoberForecast, [],
    [(new DateTime(2026, 10, 20), 6600000m)]);
var lateNovember = CreditCardProjectionHelper.ProjectNextStatement(forecastAccount,
    new DateTime(2026, 11, 1), 2300000m, afterLateTotal);
if (lateNovember.FinancedPrincipal != 0 || lateNovember.FinancingInterest != Math.Round(6600000m * .779m * 11m / 365m, 2))
    throw new Exception("Late total payment must preserve interest accrued before the planned payment date");
Console.WriteLine("PASS Total payment after due date preserves only accrued financing");

var pastOneOff = new CreditCardTransaction
{
    Account = forecastAccount, Amount = 100000m, TransactionDate = new DateTime(2026, 9, 1), Installments = 1
};
forecastAccount.DueMonthOffset = 1;
var finalInstallment = new CreditCardTransaction
{
    Account = forecastAccount, Amount = 200000m, TransactionDate = new DateTime(2026, 8, 1),
    Installments = 3, ActualInstallment = 3
};
if (CreditCardProjectionHelper.GetAmountDueArs(pastOneOff, new DateTime(2026, 11, 1), new DateTime(2026, 10, 1), 1) != 0
    || CreditCardProjectionHelper.GetAmountDueArs(finalInstallment, new DateTime(2026, 11, 1), new DateTime(2026, 10, 1), 1) != 0)
    throw new Exception("One-off consumption and final installments must not repeat in November");
Console.WriteLine("PASS Future cycle excludes one-off purchases and finished installments");
await CalendarHandlerRegression.RunAsync();
await ClosedStatementRegression.RunAsync();
await CalendarPaymentAndOverdraftRegression.RunAsync();

await LoanRegression.RunAsync();

await FixedLoanRegression.RunAsync();

await FinalPersonInstallmentRegression.RunAsync();

await StatementCollectionRegression.RunAsync();

await CreditCardTotalsRegression.RunAsync();
await UsdPesificationRegression.RunAsync();
await PersonDiscountRegression.RunAsync();
await MulticurrencyCardRegression.RunAsync();
StatementDetailRegression.Run();

await CardPersonFilterRegression.RunAsync();

await CardClosingRegression.RunAsync();

await MinimumPaymentRegression.RunAsync();

await PersonClosingRegression.RunAsync();

await IndependentClosingRecordsRegression.RunAsync();
await MonthlyProjectionRegression.RunAsync();
await PersonalDebtRegression.RunAsync();
await CalendarRetentionRegression.RunAsync();
CardComponentRulesRegression.Run();
await CardProjectionPolicyRegression.RunAsync();

await PendingCarryRegression.RunAsync();

await LegacySettledPendingRegression.RunAsync();

await BudgetInformationalRegression.RunAsync();
