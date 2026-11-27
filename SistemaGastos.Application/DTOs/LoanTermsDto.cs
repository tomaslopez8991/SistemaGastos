namespace SistemaGastos.Application.DTOs;

public class LoanTermsDto
{
    public decimal OriginalPrincipal { get; set; }
    public int? PaymentDay { get; set; }
    public int TotalInstallments { get; set; }
    public int RemainingInstallments { get; set; }
    public decimal? PayoffAmount { get; set; }
    public DateTime? PayoffQuoteDate { get; set; }
}

public record LoanSummaryDto(int ID, decimal OriginalPrincipal, int TotalInstallments,
    int PaidInstallments, int RemainingInstallments, decimal ScheduledRemainingAmount,
    decimal? PayoffAmount, DateTime? PayoffQuoteDate, string Currency);
