using System.Text.Json;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardProjectionHelper
{
    public static bool HasManualStatementAmount(FixedExpense statement)
    {
        if (string.IsNullOrWhiteSpace(statement.StatementConsolidationDetails)) return false;
        try
        {
            using var doc = JsonDocument.Parse(statement.StatementConsolidationDetails);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ManualAmountCorrection", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    public sealed record StatementState(FixedExpense Statement, IReadOnlyList<(DateTime Date, decimal Amount)> Payments);

    public static StatementState ApplyPlannedPayments(FixedExpense statement,
        IEnumerable<(DateTime Date, decimal Amount)> actualPayments,
        IEnumerable<(DateTime Date, decimal Amount)> plannedPayments)
    {
        var planned = plannedPayments.ToList();
        // Esta copia pertenece a la proyección; nunca modificar el resumen real.
        var projected = new FixedExpense
        {
            Amount = Math.Max(0, statement.Amount - planned.Sum(p => p.Amount)),
            Currency = statement.Currency,
            PaymentYearMonth = statement.PaymentYearMonth,
            PaymentDay = statement.PaymentDay,
            StatementDueDate = statement.StatementDueDate,
            StatementMinimumPayment = statement.StatementMinimumPayment,
            StatementMinimumDetails = statement.StatementMinimumDetails,
            StatementPenaltyInterest = statement.StatementPenaltyInterest,
            StatementAdditionalCharges = statement.StatementAdditionalCharges,
            StatementMinimumEstimatedPercentage = statement.StatementMinimumEstimatedPercentage,
            StatementPurchases = statement.StatementPurchases, FinancedPrincipal = statement.FinancedPrincipal,
            FinancingVat = statement.FinancingVat, FinancingStampTax = statement.FinancingStampTax,
            FinancingInterest = statement.FinancingInterest
        };
        return new(projected, actualPayments.Concat(planned).ToList());
    }

    public static decimal EffectiveAnnualRate(Account account) {
        var terms=account.CreditCardConfiguration;
        return terms.UseMonthlyRate && terms.FinancingMonthlyRate.HasValue
            ? terms.FinancingMonthlyRate.Value*365m/30m : account.CreditCardFinancingAnnualRate;
    }

    public static FixedExpense ProjectNextStatement(Account account, DateTime month,
        decimal purchases, StatementState? previous, DateTime? frozenDueDate = null,
        decimal? frozenAnnualRate = null, decimal? frozenVatRate = null, decimal? frozenStampRate = null,
        CardPurchaseBuckets? purchaseBuckets = null, decimal additionalCharges = 0)
    {
        var dueDate = frozenDueDate ?? CreditCardCycleHelper.MonthStart(month).AddDays(Math.Clamp(account.DueDay ?? 10,
            1, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
        var terms=account.CreditCardConfiguration;
        var annual=frozenAnnualRate ?? EffectiveAnnualRate(account);
        var financing = previous == null ? new CreditCardFinancingCalculator.Result(0, 0)
            : CreditCardFinancingCalculator.Calculate(previous.Statement, dueDate,
                account.Currency == "USD" ? 0 : annual, previous.Payments, terms.UseComponentMinimum);
        var penalty=previous==null || account.Currency=="USD"?0:CreditCardFinancingCalculator.Penalty(previous.Statement,dueDate,terms.PenaltyAnnualRate,previous.Payments);
        financing=financing with{Interest=financing.Interest+penalty};
        var vat = Math.Round(financing.Interest * (frozenVatRate ?? account.CreditCardFinancingVatRate) / 100m, 2);
        var stamp = account.Currency == "USD" ? 0 : Math.Round(
            Math.Max(0,purchases + financing.CarriedPrincipal + financing.Interest + vat + additionalCharges)
            * (frozenStampRate ?? account.CreditCardStampTaxRate) / 100m, 2);
        var projected = new FixedExpense
        {
            Amount = purchases + financing.CarriedPrincipal + financing.Interest + vat + stamp + additionalCharges,
            StatementPenaltyInterest = penalty, StatementAdditionalCharges = additionalCharges,
            Currency = account.Currency,
            PaymentYearMonth = month.ToString("yyyy-MM"),
            PaymentDay = dueDate.Day,
            StatementDueDate = dueDate,
            StatementPurchases = purchases,
            StatementAnnualRate = annual,
            StatementVatRate = frozenVatRate ?? account.CreditCardFinancingVatRate,
            StatementStampRate = frozenStampRate ?? account.CreditCardStampTaxRate,
            FinancedPrincipal = financing.CarriedPrincipal,
            FinancingInterest = financing.Interest,
            FinancingVat = vat,
            FinancingStampTax = stamp
        };
        CreditCardMinimumHelper.Estimate(account, projected, previous?.Statement, previous?.Payments.Sum(p => p.Amount) ?? 0, purchaseBuckets);
        return projected;
    }

    public static FixedExpense ReprojectExistingStatement(Account account, FixedExpense statement,
        DateTime month, StatementState previous, decimal actualPaymentsNative)
    {
        if (HasManualStatementAmount(statement)) return statement;
        var purchases = statement.StatementPurchases ?? Math.Max(0,
            statement.Amount + actualPaymentsNative - statement.FinancedPrincipal
            - statement.FinancingInterest - statement.FinancingVat - statement.FinancingStampTax - (statement.StatementAdditionalCharges??0));
        var projected = ProjectNextStatement(account, month, purchases, previous, statement.StatementDueDate,
            statement.StatementAnnualRate, statement.StatementVatRate, statement.StatementStampRate,
            CreditCardMinimumHelper.Read(statement)?.Purchases, statement.StatementAdditionalCharges ?? 0);
        CreditCardUsdPesificationHelper.AddFrozenConversion(projected, statement);
        // Re-estimate only if this saved statement has no captured minimum; do not replace an official amount.
        projected.StatementMinimumPayment = statement.StatementMinimumPayment;
        projected.StatementMinimumEstimatedPercentage = statement.StatementMinimumEstimatedPercentage;
        projected.StatementMinimumDetails = statement.StatementMinimumDetails;
        CreditCardMinimumHelper.Estimate(account, projected, previous.Statement, previous.Payments.Sum(p => p.Amount));
        projected.ID = statement.ID;
        projected.Name = statement.Name;
        projected.StatementDueDate = statement.StatementDueDate ?? projected.StatementDueDate;
        projected.FinancingClosingDate = statement.FinancingClosingDate;
        projected.StatementClosingDate = statement.StatementClosingDate;
        projected.StatementConsolidationDetails = statement.StatementConsolidationDetails;
        projected.Amount = Math.Max(0, projected.Amount - actualPaymentsNative);
        return projected;
    }

    /// <summary>Amount ya es remanente; mínimo/personalizado descuentan pagos previos de su objetivo.</summary>
    public static decimal GetPendingPaymentArs(Account account, FixedExpense statement,
        TcProjectionMode mode, decimal? customArs, decimal dolarRate, decimal paidOnStatementArs)
    {
        var rate = account.Currency == "USD" ? dolarRate : 1m;
        if (rate <= 0) throw new InvalidOperationException("Cotización inválida para proyectar el pago de tarjeta.");
        var remaining = Math.Max(0, statement.Amount * rate);
        var paid = Math.Max(0, paidOnStatementArs);
        var minimum = statement.StatementMinimumPayment.HasValue ? statement.StatementMinimumPayment.Value * rate
            : account.MinimumPaymentManualOverride.HasValue
            ? account.MinimumPaymentManualOverride.Value * rate
            : account.MinimumPaymentPercentage.HasValue
                ? (remaining + paid) * account.MinimumPaymentPercentage.Value / 100m
                : remaining + paid;
        var target = mode switch
        {
            TcProjectionMode.Minimo => Math.Max(0, minimum - paid),
            TcProjectionMode.Personalizado => Math.Max(0, (customArs ?? remaining + paid) - paid),
            _ => remaining
        };
        return Math.Clamp(target, 0, remaining);
    }

    public static (TcProjectionMode Mode,TcDistributionStrategy Strategy) CalendarPolicy(Account account,DateTime month,DateTime today,CreditCardProjectionScenario? scenario)
    {
        var future=CreditCardCycleHelper.MonthDiff(CreditCardCycleHelper.MonthStart(today),CreditCardCycleHelper.MonthStart(month))>=2;
        return future ? (TcProjectionMode.Minimo,TcDistributionStrategy.LumpSumBeforeDueDate)
            : (scenario?.Mode ?? account.TcProjectionMode,scenario?.DistributionStrategy ?? account.TcDistributionStrategy);
    }

    public static IReadOnlyList<(DateTime Date, decimal Amount)> GetPlannedPaymentsArs(
        Account account, FixedExpense statement, DateTime month, DateTime today,
        CreditCardProjectionScenario? scenario, decimal dolarRate, decimal paidOnStatementArs = 0m)
    {
        var rate = account.Currency == "USD" ? dolarRate : 1m;
        var (mode,strategy)=CalendarPolicy(account,month,today,scenario);
        var customArs = scenario?.CustomAmount ?? account.TcCustomPaymentAmount * rate;
        var selected = GetPendingPaymentArs(account, statement, mode, customArs, dolarRate, paidOnStatementArs);
        if (selected <= 0) return [];
        var days = DateTime.DaysInMonth(month.Year, month.Month);
        var dueDay = Math.Clamp(statement.StatementDueDate?.Day ?? statement.PaymentDay, 1, days);
        var closingDay = Math.Clamp(statement.FinancingClosingDate?.Day ?? account.ClosingDay ?? days, 1, days);
        var isCurrent = month.Year == today.Year && month.Month == today.Month;
        if (strategy is TcDistributionStrategy.LumpSumBeforeClosingDate or TcDistributionStrategy.LumpSumOnClosingDate
            or TcDistributionStrategy.LumpSumBeforeDueDate)
        {
            var reference = strategy == TcDistributionStrategy.LumpSumBeforeDueDate ? dueDay : closingDay;
            var day = strategy == TcDistributionStrategy.LumpSumOnClosingDate ? reference : Math.Max(1, reference - 1);
            if (statement.StatementClosingDate.HasValue && strategy is TcDistributionStrategy.LumpSumBeforeClosingDate or TcDistributionStrategy.LumpSumOnClosingDate) day = dueDay;
            if (isCurrent) day = Math.Max(day, today.Day);
            return [(CreditCardCycleHelper.MonthStart(month).AddDays(day - 1), selected)];
        }
        var start = isCurrent ? Math.Max(dueDay, today.Day) : dueDay;
        var end = isCurrent && (statement.Name.StartsWith("Saldo restante", StringComparison.OrdinalIgnoreCase)
            || today.Day > dueDay || closingDay < start) ? days : Math.Max(start, closingDay);
        if (statement.StatementClosingDate.HasValue) end = start;
        var excluded = strategy == TcDistributionStrategy.Weekdays
            ? Enumerable.Range(start, end - start + 1).Where(day => new DateTime(month.Year, month.Month, day).DayOfWeek
                is DayOfWeek.Saturday or DayOfWeek.Sunday).ToList() : [];
        return DistributionHelper.Distribute(selected, start, end, excluded, days)
            .Select(p => (CreditCardCycleHelper.MonthStart(month).AddDays(p.Key - 1), p.Value)).ToList();
    }

    public static decimal GetAmountDueArs(CreditCardTransaction transaction, DateTime targetMonth, DateTime currentMonth, decimal dolarRate)
    {
        if (transaction.Account is null) return 0m;

        var target = CreditCardCycleHelper.MonthStart(targetMonth);
        var current = CreditCardCycleHelper.MonthStart(currentMonth);
        var firstDue = CreditCardCycleHelper.GetDueMonth(transaction);
        if (target < firstDue) return 0m;

        var installments = transaction.Installments ?? 1;
        if (installments > 1)
        {
            var installment = (transaction.ActualInstallment ?? 1)
                + CreditCardCycleHelper.MonthDiff(current, target);
            if (installment < 1 || installment > installments) return 0m;
        }
        else if (!transaction.Fixed && target != firstDue)
        {
            return 0m;
        }

        return transaction.Account.Currency == "USD" ? transaction.Amount * dolarRate : transaction.Amount;
    }

}
