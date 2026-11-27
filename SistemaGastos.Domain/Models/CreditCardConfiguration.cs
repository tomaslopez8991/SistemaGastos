using System.Text.Json;
namespace SistemaGastos.Domain.Models;

public class CreditCardConfiguration
{
    public bool UseComponentMinimum { get; set; }
    public decimal? PurchaseLimit { get; set; }
    public decimal? FinancingLimit { get; set; }
    public decimal? FinancingMonthlyRate { get; set; }
    public bool UseMonthlyRate { get; set; }
    public decimal PenaltyAnnualRate { get; set; }
    public decimal? EstimatedExchangeRate { get; set; }
    public decimal UsdPerceptionRate { get; set; }
    public decimal ChargesPercentage { get; set; } = 100;
    public decimal PreviousBalancePercentage { get; set; } = 4;
    public decimal ShortPurchasesPercentage { get; set; } = 4;
    public decimal MediumPurchasesPercentage { get; set; } = 10;
    public decimal LongPurchasesPercentage { get; set; } = 50;
    public decimal CashAdvancePercentage { get; set; } = 100;
    public decimal ExcessPercentage { get; set; } = 100;
    public decimal UnpaidMinimumPercentage { get; set; } = 100;
    public static CreditCardConfiguration Read(string? json) {
        try { return string.IsNullOrWhiteSpace(json)?new():JsonSerializer.Deserialize<CreditCardConfiguration>(json)??new(); }
        catch(JsonException){return new();}
    }
    public void Validate() {
        if(PurchaseLimit<0 || FinancingLimit<0 || FinancingMonthlyRate is <0 or >100 || PenaltyAnnualRate is <0 or >1000
            || EstimatedExchangeRate<=0 || UsdPerceptionRate is <0 or >100
            || (UseMonthlyRate && !FinancingMonthlyRate.HasValue))throw new ArgumentException("Revisá límites, cotización y tasas de la tarjeta.");
        foreach(var pct in new[]{ChargesPercentage,PreviousBalancePercentage,ShortPurchasesPercentage,MediumPurchasesPercentage,LongPurchasesPercentage,CashAdvancePercentage,ExcessPercentage,UnpaidMinimumPercentage})
            if(pct<0 || pct>100)throw new ArgumentException("Los porcentajes del mínimo deben estar entre 0 y 100.");
    }
}
