using MediatR;
using SistemaGastos.Application.DTOs;

namespace SistemaGastos.Application.Features.FixedExpense.Queries;

public record GetFixedExpenseFormQuery(int UserID, int? ID = null, int? Year = null, int? Month = null) : IRequest<FixedExpenseFormDto>;