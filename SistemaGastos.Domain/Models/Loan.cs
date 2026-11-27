using System.ComponentModel.DataAnnotations.Schema;
namespace SistemaGastos.Domain.Models;

public class Loan
{
    public int ID { get; set; }
    public int UserID { get; set; }
    public int AccountID { get; set; }
    public int CategoryID { get; set; }
    public string Description { get; set; } = "";
    public string Currency { get; set; } = "ARS";
    public decimal OriginalPrincipal { get; set; }
    public decimal InstallmentAmount { get; set; }
    public int PaymentDay { get; set; }
    public int TotalInstallments { get; set; }
    public int PaidInstallments { get; set; }
    public decimal? PayoffAmount { get; set; }
    public DateTime? PayoffQuoteDate { get; set; }
    public DateTime? SettledAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    [NotMapped] public int RemainingInstallments => SettledAt.HasValue ? 0 : TotalInstallments - PaidInstallments;
    [NotMapped] public decimal ScheduledRemainingAmount => RemainingInstallments * InstallmentAmount;
}
