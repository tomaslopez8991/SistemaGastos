namespace SistemaGastos.Application.Helpers;

public static class BudgetDistributionHelper
{
    public static List<int> ParseDays(string? days, int year, int month)
    {
        var count = DateTime.DaysInMonth(year, month);
        var values = (days ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (values.Any(x => !int.TryParse(x, out var day) || day < 1 || day > count))
            throw new InvalidOperationException("Los días elegidos deben ser números válidos del mes separados por comas.");
        return values.Select(int.Parse).Distinct().Order().ToList();
    }

    public static Dictionary<int, decimal> Distribute(decimal remaining, string mode, string? days,
        int year, int month, DateTime today)
    {
        var start = new DateTime(year, month, 1);
        if (mode == "None" || remaining <= 0 || start.AddMonths(1) <= today.Date) return new();
        var eligible = mode == "Selected" ? ParseDays(days, year, month)
            : Enumerable.Range(1, DateTime.DaysInMonth(year, month)).Where(day => mode == "Daily"
                || (mode == "Weekdays" && new DateTime(year, month, day).DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)).ToList();
        eligible = eligible.Where(day => new DateTime(year, month, day) >= today.Date).ToList();
        if (eligible.Count == 0) return new();
        var cents = (long)Math.Round(remaining * 100m, 0, MidpointRounding.AwayFromZero);
        var baseCents = cents / eligible.Count;
        var remainder = cents % eligible.Count;
        return eligible.Select((day, i) => (day, amount: (baseCents + (i < remainder ? 1 : 0)) / 100m))
            .ToDictionary(x => x.day, x => x.amount);
    }
}
