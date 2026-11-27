using MediatR;
namespace SistemaGastos.Application.Features.TmpTransactions.Commands;
public record DismissCalendarItemCommand(int UserID, string SourceType, long SourceID, int Year, int Month, int Day) : IRequest<bool>;
