using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Models;

internal static class StatementDetailRegression
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    public static void Run()
    {
        var card = new Account { ID = 12, Name = "VISA", Currency = "ARS", CreditCardFinancingAnnualRate = 200,
            CreditCardFinancingVatRate = 35, CreditCardStampTaxRate = 5, DueDay = 11 };
        var previous = new FixedExpense { Amount = 5838822.68m, FinancingInterest = 296775.46m,
            Currency = "ARS", PaymentYearMonth = "2026-10", StatementDueDate = new DateTime(2026, 10, 9) };
        var next = new FixedExpense { ID = 56, Currency = "ARS", PaymentYearMonth = "2026-11",
            StatementDueDate = new DateTime(2026, 11, 10), Amount = 8788177.14m,
            StatementPurchases = 2277782.51m, FinancedPrincipal = 5939854.10m,
            FinancingInterest = 385399.08m, FinancingVat = 80933.81m, FinancingStampTax = 104207.64m,
            StatementAnnualRate = 77.9m, StatementVatRate = 21m, StatementStampRate = 1.2m,
            PesifiedUsdPrincipal = 101031.42m, PesifiedUsdInterest = 6900.03m,
            PesifiedUsdVat = 1449.01m, PesifiedUsdStampTax = 1312.57m };
        var payment = new[] { (new DateTime(2026, 10, 9), 809630m) };
        var interest = CreditCardFinancingCalculator.Calculate(previous, next.StatementDueDate.Value, 77.9m, payment);
        Check(interest.Interest == 378499.05m && interest.CarriedPrincipal == 5838822.68m,
            "Local October minimum payment yields 32 days of financing without duplicate principal");
        var detail = CreditCardStatementDetailHelper.Build(card, next, 0, 2703995.28m, previous);
        Check(detail.GrossTotal == 8788177.14m && detail.Remaining == 8788177.14m && detail.CompositionDifference == 0,
            "Local saved VISA statement reconciles principal, purchases, interest, VAT and stamp to the cent");
        Check(detail.PurchaseDifference == 426212.77m && detail.Purchases == 2277782.51m,
            "Editable module difference is exposed separately without overwriting captured purchases");
        Check(detail.CarriedPrincipal - detail.ConvertedUsdPrincipal == 5838822.68m
            && detail.Interest - detail.ConvertedUsdInterest == interest.Interest,
            "Converted USD principal and interest are explicit subsets and counted once");
        Check(detail.InterestDays == 32 && detail.AnnualRate == 77.9m && detail.VatRate == 21m && detail.StampRate == 1.2m,
            "Saved statement exposes frozen rates and financing dates instead of changed account rates");
        var projected = CreditCardProjectionHelper.ReprojectExistingStatement(card, next,
            new DateTime(2026, 11, 1), new(previous, payment), 0);
        Check(projected.Amount == next.Amount && projected.StatementAnnualRate == 77.9m
            && projected.StatementVatRate == 21m && projected.StatementStampRate == 1.2m,
            "Reprojection of a captured statement preserves its rates and frozen due date");
        Check(projected.PesifiedUsdPrincipal == next.PesifiedUsdPrincipal
            && projected.PesifiedUsdInterest == next.PesifiedUsdInterest,
            "Reprojected composition retains the converted USD audit components");
        next.Amount -= 100000m;
        detail = CreditCardStatementDetailHelper.Build(card, next, 100000m, 2703995.28m, previous);
        Check(detail.Payments == 100000m && detail.CompositionDifference == 0,
            "Partial receipts are deducted once from gross composition");
        detail = CreditCardStatementDetailHelper.Build(card, next, 99999m);
        Check(detail.CompositionDifference == -1m && detail.Purchases == 2277782.51m,
            "Composition mismatch is flagged rather than concealed inside purchases");
        var usd = CreditCardStatementDetailHelper.Build(new Account { Currency = "USD" },
            new FixedExpense { Currency = "USD", Amount = 80, StatementPurchases = 100 }, 30000m);
        Check(usd.Payments == 20 && usd.CashPaymentsArs == 30000m && usd.GrossTotal == 100,
            "Historic dollar receipts retain native USD without conversion at today's quote");
    }
}
