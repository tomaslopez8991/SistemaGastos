using MediatR;
using SistemaGastos.Application.DTOs;

namespace SistemaGastos.Application.Features.TmpTransactions.Queries;

public record GetDailyBalancesQuery(int UserID, int Year, int Month, int? AccountId = null, DebtCalendarPlanOverride? DebtOverride = null) : IRequest<DailyCalendarDto>;

public record DebtCalendarPlan(DateTime Date, decimal Amount);
public record DebtCalendarPlanOverride(int DebtID, int AccountID, List<DebtCalendarPlan> Plans);
