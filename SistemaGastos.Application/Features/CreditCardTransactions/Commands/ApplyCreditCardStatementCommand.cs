using MediatR;
using SistemaGastos.Application.DTOs;

namespace SistemaGastos.Application.Features.CreditCardTransactions.Commands;

public record ApplyCreditCardStatementCommand(
    int UserID,
    int AccountID,
    int CategoryID,
    List<CreditCardStatementApplyItemDto> Items) : IRequest<CreditCardStatementApplyResultDto>;
