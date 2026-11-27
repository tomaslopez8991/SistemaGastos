namespace SistemaGastos.Domain.Models;

/// <summary>
/// Marca una cuenta para el cálculo automático de intereses diarios sobre su saldo
/// (ej: descubierto bancario) y define la tasa a aplicar.
/// </summary>
public class AccountInterestSetting
{
    // Tope de utilización en cuentas en pesos, independiente de la alerta de saldo.
    public const decimal MaximumOverdraftArs = 2_000_000m;

    public decimal GetChargeableOverdraft(decimal balance, string currency = "ARS")
    {
        var overdraft = balance < 0 ? Math.Abs(balance) : 0m;
        return currency == "ARS" ? Math.Min(overdraft, MaximumOverdraftArs) : overdraft;
    }

    public decimal CalculateDailyInterest(decimal balance, string currency = "ARS") =>
        Math.Round(GetChargeableOverdraft(balance, currency) * InterestRate / 365m, 2);

    // Conservar devengos registrados bajo el límite; corregir bases excedidas y días sin descubierto.
    public decimal LimitRecordedDailyInterest(decimal balance, decimal recordedInterest, string currency = "ARS") =>
        balance >= 0 ? 0m : currency == "ARS" && balance < -MaximumOverdraftArs
            ? CalculateDailyInterest(balance, currency) : recordedInterest;

    public int ID { get; set; }
    public int AccountID { get; set; }
    public int UserID { get; set; }

    /// <summary>Tasa anual aplicada en la fórmula (saldo * Rate * días) / 365.</summary>
    public decimal InterestRate { get; set; } = 1.55m;

    public bool ApplyVat { get; set; } = true;
    public decimal VatRate { get; set; } = 0.21m;
    public bool ApplyStampTax { get; set; } = true;
    public decimal StampTaxAnnualRate { get; set; } = 0.012m;

    public bool Enabled { get; set; } = true;

    public DateTime CreatedAt { get; set; }

    public virtual Account Account { get; set; } = null!;
    public virtual Login User { get; set; } = null!;
}
