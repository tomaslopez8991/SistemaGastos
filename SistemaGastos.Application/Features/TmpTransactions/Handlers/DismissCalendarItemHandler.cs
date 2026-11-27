using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class DismissCalendarItemHandler(IApplicationDbContext context, ISender sender)
    : IRequestHandler<DismissCalendarItemCommand, bool>
{
    public async Task<bool> Handle(DismissCalendarItemCommand request, CancellationToken ct)
    {
        if (request.UserID <= 0 || request.SourceID <= 0 || request.Year is < 1 or > 9999
            || request.Month is < 1 or > 12 || request.Day < 1
            || request.Day > DateTime.DaysInMonth(request.Year, request.Month)
            || request.SourceType is not ("Planificado" or "GastoFijo" or "IngresoFijo" or "Personas")) return false;
        var date = new DateTime(request.Year, request.Month, request.Day);
        if (date >= DateTime.Today) return false;
        var key = date.ToString("yyyy-MM");
        var type = "Omitido:" + request.SourceType;
        if (await context.ProjectionScheduleOverride.AnyAsync(o => o.UserID == request.UserID
            && o.SourceType == type && o.SourceID == request.SourceID && o.YearMonth == key && o.OriginalDay == request.Day, ct)) return true;
        // Validate against the user's actual pending calendar, never against client labels.
        var calendar = await sender.Send(new GetDailyBalancesQuery(request.UserID, request.Year, request.Month), ct);
        if (!calendar.Days.Where(d => d.Day == request.Day).SelectMany(d => d.Items).Any(i =>
            i.SourceType == request.SourceType && i.SourceId == request.SourceID && i.IsOverdue && !i.IsRecorded
            && !i.TcAccountId.HasValue)) return false;
        context.ProjectionScheduleOverride.Add(new ProjectionScheduleOverride {
            UserID = request.UserID, SourceType = type, SourceID = request.SourceID,
            YearMonth = key, OriginalDay = request.Day, TargetDay = request.Day });
        await context.SaveChangesAsync(ct);
        return true;
    }
}
