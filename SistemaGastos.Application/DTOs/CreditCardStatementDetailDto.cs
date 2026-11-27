namespace SistemaGastos.Application.DTOs;

/// <summary>Importes en la moneda original del resumen. Las referencias al módulo actual no se suman al cierre.</summary>
public class CreditCardStatementDetailDto
{
    public int AccountId { get; set; }
    public int StatementId { get; set; }
    public string AccountName { get; set; } = "";
    public string Currency { get; set; } = "ARS";
    public string? PaymentYearMonth { get; set; }
    public string? DueDate { get; set; }
    public string? ClosingDate { get; set; }
    public bool IsProjection { get; set; }
    public decimal? SavedRemaining { get; set; }
    public bool HasCapturedPurchases { get; set; }
    public decimal Purchases { get; set; }
    public decimal? CurrentModulePurchases { get; set; }
    public decimal? PurchaseDifference { get; set; }
    public decimal CarriedPrincipal { get; set; }
    public decimal ConvertedUsdPrincipal { get; set; }
    public decimal PenaltyInterest { get; set; }
    public decimal AdditionalCharges { get; set; }
    public SistemaGastos.Application.Helpers.CardMinimumBreakdown? MinimumBreakdown { get; set; }
    public decimal Interest { get; set; }
    public decimal ConvertedUsdInterest { get; set; }
    public decimal ConvertedUsdVat { get; set; }
    public decimal ConvertedUsdStampTax { get; set; }
    public decimal StampBase { get; set; }
    public List<CreditCardUsdConversionDetailDto> UsdConversions { get; set; } = new();
    public decimal Vat { get; set; }
    public decimal StampTax { get; set; }
    public decimal GrossTotal { get; set; }
    public decimal? MinimumPayment { get; set; }
    public decimal? MinimumEstimatedPercentage { get; set; }
    public decimal? RemainingMinimumPayment { get; set; }
    public decimal Payments { get; set; }
    public decimal CashPaymentsArs { get; set; }
    public decimal Remaining { get; set; }
    public decimal CompositionDifference { get; set; }
    public decimal AnnualRate { get; set; }
    public decimal VatRate { get; set; }
    public decimal StampRate { get; set; }
    public string? InterestFrom { get; set; }
    public string? InterestThrough { get; set; }
    public int InterestDays { get; set; }
}

public record CreditCardUsdConversionDetailDto(string DueDate, decimal UsdAmount, decimal ExchangeRate,
    decimal PrincipalArs, decimal InterestArs, decimal VatArs, decimal StampArs);
