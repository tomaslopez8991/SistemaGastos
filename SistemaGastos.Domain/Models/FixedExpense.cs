using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SistemaGastos.Domain.Models
{
    public class FixedExpense
    {
        public int ID { get; set; }
        public int? LoanID { get; set; }
        public virtual Loan? Loan { get; set; }
        public int UserID { get; set; }
        public int AccountID { get; set; }
        public int CategoryID { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        /// <summary>"ARS" o "USD". El Amount se almacena en la moneda original.</summary>
        public string Currency { get; set; } = "ARS";
        public int PaymentDay { get; set; }
        public string? LogoUrl { get; set; }
        public bool Active { get; set; }
        /// <summary>Mes a partir del cual se incluye en proyecciones. Null = siempre activo.</summary>
        public DateTime? StartDate { get; set; }
        public DateTime? LastGeneratedDate { get; set; }

        public int? PersonID { get; set; }
        public decimal? PersonPercentage { get; set; }

        /// <summary>Día del mes (1-31) hasta el cual se reparte el monto. Null = sin distribución.</summary>
        public int? DistributionEndDay { get; set; }
        /// <summary>Días del mes (separados por coma) sin movimiento dentro del rango de distribución.</summary>
        public string? ExcludedDays { get; set; }
        /// <summary>Meses pausados (YYYY-MM separados por coma). Pausado = no aparece en proyecciones ese mes.</summary>
        public string? PausedMonths { get; set; }

        /// <summary>Para registros auto-generados de pago de TC: ID de la cuenta TC a saldar.</summary>
        public int? CreditCardAccountID { get; set; }
        /// <summary>Para registros auto-generados de TC: mes al que aplica (YYYY-MM). Null = gasto recurrente normal.</summary>
        public string? PaymentYearMonth { get; set; }
        public DateTime? StatementDueDate { get; set; }
        /// <summary>Cierre de origen consolidado; evita congelar prematuramente y recontar consumos editados después.</summary>
        public DateTime? StatementClosingDate { get; set; }
        public string? StatementConsolidationDetails { get; set; }
        /// <summary>Objetivo mínimo del resumen en moneda original; no es un pago realizado.</summary>
        public string? StatementMinimumDetails { get; set; }
        public decimal? StatementPenaltyInterest { get; set; }
        public decimal? StatementAdditionalCharges { get; set; }
        public decimal? StatementMinimumPayment { get; set; }
        /// <summary>Porcentaje congelado de la estimación; null con mínimo cargado manualmente.</summary>
        public decimal? StatementMinimumEstimatedPercentage { get; set; }
        public DateTime? FinancingClosingDate { get; set; }

        /// <summary>Fecha en que el saldo pendiente fue trasladado al resumen siguiente.</summary>
        public DateTime? RolledOverDate { get; set; }
        /// <summary>Capital impago incorporado desde el resumen anterior.</summary>
        public decimal FinancedPrincipal { get; set; }
        public decimal PesifiedUsdPrincipal { get; set; }
        public decimal PesifiedUsdInterest { get; set; }
        public decimal PesifiedUsdVat { get; set; }
        public decimal PesifiedUsdStampTax { get; set; }
        /// <summary>Auditoría de conversiones USD a ARS: origen, vencimiento, cotización e importes.</summary>
        public string? UsdPesificationDetails { get; set; }
        /// <summary>Consumos del ciclo, sin deuda anterior ni cargos. Null identifica resúmenes antiguos pendientes de reconstrucción.</summary>
        public decimal? StatementPurchases { get; set; }
        public decimal? StatementAnnualRate { get; set; }
        public decimal? StatementVatRate { get; set; }
        public decimal? StatementStampRate { get; set; }
        /// <summary>Interes estimado por financiar el saldo anterior.</summary>
        public decimal FinancingInterest { get; set; }
        /// <summary>IVA estimado aplicado al interes de financiacion.</summary>
        public decimal FinancingVat { get; set; }
        /// <summary>Impuesto de sellos estimado asociado a la financiacion.</summary>
        public decimal FinancingStampTax { get; set; }

        public virtual Login User { get; set; } = null!;
        public virtual Account Account { get; set; } = null!;
        public virtual Category Category { get; set; } = null!;
        public virtual Person? Person { get; set; }
        public virtual Account? CreditCardAccount { get; set; }
    }
}
