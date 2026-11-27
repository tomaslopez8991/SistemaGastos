using SistemaGastos.Domain.Enums;
using TcProjectionMode = SistemaGastos.Domain.Enums.TcProjectionMode;

namespace SistemaGastos.Application.DTOs;

public record AccountDto
{
    public SistemaGastos.Domain.Models.CreditCardConfiguration? CreditCardConfiguration { get; init; }
    public int ID { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Currency { get; init; } = string.Empty;
    public decimal Balance { get; init; }
    public decimal? BalanceWarningThreshold { get; init; } = -1980000m;
    public string Description { get; init; } = string.Empty;
    public string Cbu { get; init; } = string.Empty;
    public AccountType Type { get; init; }
    public int? ClosingDay {  get; init; }
    public int? DueDay { get; init; }
    public int? DueMonthOffset { get; init; }
    public string? CreditCardGroupName { get; init; }
    public decimal? MinimumPaymentPercentage { get; init; }
    public decimal? MinimumPaymentManualOverride { get; init; }
    public decimal? EffectiveMinimumPayment { get; init; }
    public bool MinimumPaymentIsEstimated { get; init; }
    public string? MinimumPaymentYearMonth { get; init; }
    public TcProjectionMode TcProjectionMode { get; init; }
    public decimal? TcCustomPaymentAmount { get; init; }
    public TcDistributionStrategy TcDistributionStrategy { get; init; } = TcDistributionStrategy.Weekdays;
    public decimal CreditCardFinancingAnnualRate { get; init; } = 77.90m;
    public decimal CreditCardFinancingVatRate { get; init; } = 21m;
    public decimal CreditCardStampTaxRate { get; init; } = 1.20m;
}

public record CreateAccountDto(
    string Name,
    string Currency,
    decimal Balance,
    string? Description,
    string? Cbu,
    AccountType Type,
    int? ClosingDay,
    int? DueDay,
    int? DueMonthOffset,
    string? CreditCardGroupName,
    decimal? MinimumPaymentPercentage,
    decimal? MinimumPaymentManualOverride,
    TcProjectionMode TcProjectionMode = TcProjectionMode.Total,
    decimal? TcCustomPaymentAmount = null,
    TcDistributionStrategy TcDistributionStrategy = TcDistributionStrategy.Weekdays,
    decimal CreditCardFinancingAnnualRate = 77.90m,
    decimal CreditCardFinancingVatRate = 21m,
    decimal CreditCardStampTaxRate = 1.20m,
    decimal? BalanceWarningThreshold = -1980000m,
    SistemaGastos.Domain.Models.CreditCardConfiguration? CreditCardConfiguration = null
);

public record UpdateAccountDto(
    int ID,
    string Name,
    string Currency,
    decimal Balance,
    string? Description,
    string? Cbu,
    AccountType Type,
    int? ClosingDay,
    int? DueDay,
    int? DueMonthOffset,
    string? CreditCardGroupName,
    decimal? MinimumPaymentPercentage,
    decimal? MinimumPaymentManualOverride,
    TcProjectionMode TcProjectionMode = TcProjectionMode.Total,
    decimal? TcCustomPaymentAmount = null,
    TcDistributionStrategy TcDistributionStrategy = TcDistributionStrategy.Weekdays,
    decimal CreditCardFinancingAnnualRate = 77.90m,
    decimal CreditCardFinancingVatRate = 21m,
    decimal CreditCardStampTaxRate = 1.20m,
    decimal? BalanceWarningThreshold = -1980000m,
    SistemaGastos.Domain.Models.CreditCardConfiguration? CreditCardConfiguration = null
)
{
    public bool ConfirmStatementMinimum { get; init; }
}

public record AccountTotalDto(string Currency, decimal Total);

public record TransferDto(
    int OriginAccountId,
    int DestinationAccountId,
    decimal Amount,
    DateTime Date
);

public record AccountLookupDto(int Id, string DisplayName);
