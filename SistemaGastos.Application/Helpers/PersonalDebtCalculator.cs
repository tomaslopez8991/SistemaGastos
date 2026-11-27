using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Helpers;

public record PersonalDebtBalance(decimal Principal, decimal Interest, decimal Paid)
{
    public decimal Total => Principal + Interest;
}
public static class PersonalDebtCalculator
{
    public static PersonalDebtBalance Balance(PersonalDebt debt, DateTime asOf, IEnumerable<PersonalDebtPayment>? payments = null)
    {
        asOf = asOf.Date;
        if (asOf < debt.StartDate.Date) return new(0,0,0);
        decimal principal = debt.Principal, interest = debt.InterestMode == 3 ? debt.FixedInterest : 0, paid = 0;
        var all = (payments ?? debt.Payments).Where(p => p.Date.Date <= asOf).OrderBy(p => p.Date).ThenBy(p => p.ID).ToList();
        var rates = debt.Rates.OrderBy(r => r.EffectiveFrom).ToList();
        for (var day = debt.StartDate.Date; day <= asOf; day = day.AddDays(1))
        {
            foreach (var payment in all.Where(p => p.Date.Date == day))
            {
                var onInterest = Math.Min(interest, payment.Amount);
                interest -= onInterest;
                principal = Math.Max(0, principal - (payment.Amount - onInterest));
                paid += payment.Amount;
            }
            if (day == asOf || principal + interest <= 0) continue;
            var rate = rates.LastOrDefault(r => r.EffectiveFrom.Date <= day)?.AnnualRate ?? 0;
            if (debt.InterestMode is 1 or 2)
                interest += (principal + (debt.InterestMode == 2 ? interest : 0)) * rate / 100m / 365m;
            if(interest>1000000000000m)throw new ArgumentException("El interés excede el rango admitido. Revisá tasa y fecha inicial.");
        }
        return new(Math.Round(principal,2), Math.Round(interest,2), Math.Round(paid,2));
    }

    public static List<DebtSuggestedPayment> Recommend(PersonalDebt debt, IReadOnlyList<(DateTime Date, decimal Balance)> days, decimal buffer)
    {
        var result = new List<DebtSuggestedPayment>();
        var simulated = debt.Payments.ToList();
        decimal allocated = 0;
        for (var index = 0; index < days.Count; index++)
        {
            var day = days[index];
            if (day.Date < debt.StartDate.Date) continue;
            // Every proposed payment must preserve the buffer on all later days in the horizon.
            var minimum = days.Skip(index).Min(d => d.Balance) - allocated;
            var available = Math.Floor(Math.Max(0, minimum - buffer) * 100m) / 100m;
            var pending = Balance(debt, day.Date, simulated).Total;
            var amount = Math.Min(available, pending);
            if (amount <= 0) continue;
            result.Add(new(day.Date, amount, minimum - amount));
            simulated.Add(new PersonalDebtPayment { Date = day.Date, Amount = amount });
            allocated += amount;
        }
        return result;
    }
}
public record DebtSuggestedPayment(DateTime Date, decimal Amount, decimal MinimumBalanceAfter);
