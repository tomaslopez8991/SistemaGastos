using MediatR;
using SistemaGastos.Application.DTOs;

namespace SistemaGastos.Application.Features.CreditCardTransactions.Queries;

public record CompareCreditCardStatementQuery(
    int UserID,
    int AccountID,
    byte[] FileContent) : IRequest<CreditCardStatementComparisonDto>;
