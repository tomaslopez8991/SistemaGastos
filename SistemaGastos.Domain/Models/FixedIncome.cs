using System.ComponentModel.DataAnnotations.Schema;

namespace SistemaGastos.Domain.Models;

public class FixedIncome
{
    public int ID { get; set; }
    public int UserID { get; set; }
    public int AccountID { get; set; }
    public int CategoryID { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    /// <summary>"ARS" o "USD". El Amount se almacena en la moneda original.</summary>
    public string Currency { get; set; } = "ARS";
    /// <summary>Día del mes en que se recibe el ingreso (1-31).</summary>
    public int ReceiptDay { get; set; }
    public string? LogoUrl { get; set; }
    public bool Active { get; set; }
    /// <summary>Mes a partir del cual se incluye en proyecciones. Null = siempre activo.</summary>
    public DateTime? StartDate { get; set; }
    public DateTime? LastGeneratedDate { get; set; }
    /// <summary>Monto acumulado cobrado cuando el ingreso se distribuye en varios dÃ­as.</summary>
    public decimal ReceivedAmount { get; set; }
    /// <summary>DÃ­as ya cobrados de la distribuciÃ³n mensual.</summary>
    public string? ReceivedDays { get; set; }
    /// <summary>Mes al que corresponde el progreso distribuido (YYYY-MM).</summary>
    public string? ReceiptProgressYearMonth { get; set; }

    /// <summary>Persona asociada cuando el ingreso fue generado desde el cierre de cuentas.</summary>
    public int? PersonID { get; set; }
    /// <summary>Mes único al que pertenece el cobro automático (YYYY-MM).</summary>
    public string? StatementYearMonth { get; set; }
    public DateTime? StatementClosingDate { get; set; }
    public string? StatementConsolidationDetails { get; set; }
    public decimal? PersonDiscountGrossAmount { get; set; }
    public decimal PersonDiscountAmount { get; set; }
    public string? PersonDiscountDetails { get; set; }

    public string? CollectionYearMonth { get; set; }

    /// <summary>Día del mes (1-31) hasta el cual se reparte el monto. Null = sin distribución.</summary>
    public int? DistributionEndDay { get; set; }
    /// <summary>Días del mes (separados por coma) sin movimiento dentro del rango de distribución.</summary>
    public string? ExcludedDays { get; set; }
    /// <summary>Meses pausados (YYYY-MM separados por coma). Pausado = no aparece en proyecciones ese mes.</summary>
    public string? PausedMonths { get; set; }

    public virtual Login User { get; set; } = null!;
    public virtual Account Account { get; set; } = null!;
    public virtual Category Category { get; set; } = null!;
    public virtual Person? Person { get; set; }
}
