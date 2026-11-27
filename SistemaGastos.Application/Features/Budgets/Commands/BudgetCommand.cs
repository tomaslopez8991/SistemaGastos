using MediatR;
using SistemaGastos.Application.DTOs;

namespace SistemaGastos.Application.Features.Budgets.Commands;

public record SaveBudgetCommand(SaveBudgetDto Dto, int UserId) : IRequest<bool>;
public record DeleteBudgetCommand(int Id, int UserId, int Month, int Year) : IRequest<bool>;
public record CloneFromPreviousMonthCommand(int TargetMonth, int TargetYear, int UserId) : IRequest<bool>;
