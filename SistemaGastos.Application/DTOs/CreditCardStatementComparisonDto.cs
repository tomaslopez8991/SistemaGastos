namespace SistemaGastos.Application.DTOs;

public record CreditCardStatementItemDto(
    int? SystemTransactionID,
    int? TargetAccountID,
    string? TargetAccountName,
    DateTime Date,
    string Description,
    decimal Amount,
    string Currency,
    int? ActualInstallment,
    int? Installments,
    string? Voucher,
    bool IsPending,
    string? SystemDescription = null,
    DateTime? SystemDate = null,
    decimal? SystemAmount = null,
    int? SystemActualInstallment = null,
    int? SystemInstallments = null,
    int? MatchScore = null,
    string? MatchConfidence = null,
    List<string>? MatchReasons = null);

public record CreditCardStatementComparisonDto(
    string AccountName,
    string? CardReference,
    DateTime? ClosingDate,
    DateTime? DueDate,
    int BankCount,
    int SystemCount,
    decimal BankTotalArs,
    decimal BankTotalUsd,
    decimal SystemTotalArs,
    decimal SystemTotalUsd,
    List<CreditCardStatementItemDto> Matched,
    List<CreditCardStatementItemDto> Review,
    List<CreditCardStatementItemDto> BankOnly,
    List<CreditCardStatementItemDto> SystemOnly);

public record CreditCardStatementApplyItemDto(
    string Action,
    int? SystemTransactionID,
    DateTime Date,
    string Description,
    decimal Amount,
    string Currency,
    int? ActualInstallment,
    int? Installments);

public record CreditCardStatementApplyResultDto(int Created, int Updated);
