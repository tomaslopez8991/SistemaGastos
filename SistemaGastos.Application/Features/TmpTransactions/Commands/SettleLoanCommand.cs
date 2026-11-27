using MediatR;
namespace SistemaGastos.Application.Features.TmpTransactions.Commands;
public record SettleLoanCommand(int LoanID, int UserID, decimal Amount, DateTime PaymentDate) : IRequest<bool>;
