using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class MonthlyProjectionHelper
{
    // OriginalDay=0 stores the total for the month independently of individual moved days.
    public static decimal Amount(IEnumerable<ProjectionScheduleOverride> rows, string type, long id, decimal fallback)
        => rows.FirstOrDefault(o => o.SourceType == type && o.SourceID == id && o.OriginalDay == 0)?.Amount ?? fallback;

    public static int Day(IEnumerable<ProjectionScheduleOverride> rows, string type, long id, int day, int year, int month)
    {
        if (day <= 0) return day;
        day = Math.Clamp(day, 1, DateTime.DaysInMonth(year, month));
        return rows.FirstOrDefault(o => o.SourceType == type && o.SourceID == id && o.OriginalDay == day)?.TargetDay ?? day;
    }

    public static async Task SaveAsync(IApplicationDbContext context, int user, string type, long id,
        int year, int month, int baseDay, int targetDay, decimal amount, CancellationToken ct)
    {
        var max = DateTime.DaysInMonth(year, month);
        if (targetDay < 1 || targetDay > max) throw new InvalidOperationException("Día inválido para el mes seleccionado.");
        var key = $"{year:D4}-{month:D2}";
        var rows = await context.ProjectionScheduleOverride.Where(o => o.UserID == user && o.SourceType == type
            && o.SourceID == id && o.YearMonth == key).ToListAsync(ct);
        var total = rows.FirstOrDefault(o => o.OriginalDay == 0);
        if (total == null)
        {
            total = new() { UserID = user, SourceType = type, SourceID = id, YearMonth = key, OriginalDay = 0 };
            context.ProjectionScheduleOverride.Add(total);
        }
        total.Amount = amount; total.UpdatedAt = DateTime.UtcNow;
        baseDay = Math.Clamp(baseDay, 1, max);
        var date = rows.FirstOrDefault(o => o.OriginalDay == baseDay);
        if (date == null)
        {
            date = new() { UserID = user, SourceType = type, SourceID = id, YearMonth = key, OriginalDay = baseDay };
            context.ProjectionScheduleOverride.Add(date);
        }
        date.TargetDay = targetDay; date.UpdatedAt = DateTime.UtcNow;
    }
}
