namespace SistemaGastos.Application.DTOs;

public class DailyCalendarDto
{
    public int? ReferenceAccountId { get; set; }
    public string ReferenceAccountName { get; set; } = "Consolidado (ARS)";
    public List<CalendarAccountDto> Accounts { get; set; } = new();
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthLabel { get; set; }

    /// <summary>Saldo acumulado al cierre del mes anterior (punto de partida del mes).</summary>
    public decimal StartingBalance { get; set; }
    public string StartingBalanceFmt { get; set; }

    /// <summary>Cotización dólar MEP usada para convertir montos en USD.</summary>
    public decimal DolarRate { get; set; }

    /// <summary>True si el mes solicitado es anterior al mes actual.</summary>
    public bool IsPastMonth { get; set; }

    /// <summary>True si existe al menos un ítem pendiente en el mes pasado solicitado.</summary>
    public bool HasPendingItems { get; set; }

    public List<CalendarMonthlyInterestDto> MonthlyInterest { get; set; } = new();

    public List<DailyBalanceDto> Days { get; set; } = new();
}

public class DailyBalanceDto
{
    public List<CalendarAccountBalanceDto> AccountBalances { get; set; } = new();
    public int Day { get; set; }
    /// <summary>Fecha en formato yyyy-MM-dd.</summary>
    public string Date { get; set; }

    public decimal Income { get; set; }
    public decimal Expense { get; set; }

    /// <summary>Saldo acumulado al cierre de este día.</summary>
    public decimal Balance { get; set; }
    public string BalanceFmt { get; set; }

    public bool HasBalanceWarning { get; set; }
    public List<DailyBalanceItemDto> Items { get; set; } = new();
}

public class DailyBalanceItemDto
{
    public string? PendingOriginalDate { get; set; }
    public bool IsOverdue { get; set; }
    public bool IsRecorded { get; set; }
    public decimal? BudgetLimit { get; set; }
    public decimal? BudgetSpent { get; set; }
    public decimal? BudgetRemaining { get; set; }
    public decimal? BudgetCommitted { get; set; }
    public int? BudgetPercentage { get; set; }
    public LoanSummaryDto? Loan { get; set; }
    public int? LoanInstallmentNumber { get; set; }
    public int? FundingAccountId { get; set; }
    public string? FundingAccountName { get; set; }
    public bool FundingAccountAssumed { get; set; }
    /// <summary>ID del registro origen (solo para SourceType = Planificado).</summary>
    public long? SourceId { get; set; }
    public string Description { get; set; }
    /// <summary>Monto convertido a ARS.</summary>
    public decimal Amount { get; set; }
    public string AmountFmt { get; set; }
    public bool IsIncome { get; set; }
    /// <summary>Planificado, GastoFijo, IngresoFijo, TarjetaCredito, Personas.</summary>
    public string SourceType { get; set; }
    /// <summary>Día del mes al que pertenece este ítem (para overrides por día).</summary>
    public int Day { get; set; }
    /// <summary>True si el TmpTransaction tiene distribución activa (dist.Count > 1).</summary>
    public bool IsDistributed { get; set; }
    /// <summary>ID de la cuenta TC (para items de pago de TC).</summary>
    public int? TcAccountId { get; set; }
    public string? TcCurrency { get; set; }
    public decimal? TcExchangeRate { get; set; }
    public decimal? TcNativeTotalAmount { get; set; }
    public decimal? TcNativeAmount { get; set; }
    /// <summary>Componentes por moneda de una misma tarjeta; solo presentación, sin duplicar el flujo.</summary>
    public List<DailyBalanceItemDto> TcComponents { get; set; } = new();
    /// <summary>Saldo total de la TC en ARS (para botón "Pagar total").</summary>
    public decimal? TcTotalAmount { get; set; }
    /// <summary>Pago mínimo en ARS (null si no configurado).</summary>
    public decimal? TcMinimumAmount { get; set; }
    public bool IsAutomaticPersonCollection { get; set; }
    public bool TcAutomaticMinimumProjection { get; set; }
    public string? TcProjectionMode { get; set; }
    public decimal? TcCustomAmount { get; set; }
    public string? TcDistributionStrategy { get; set; }
    public decimal? TcFinancedPrincipal { get; set; }
    public decimal? TcStatementPurchases { get; set; }
    public CreditCardStatementDetailDto? TcStatementDetail { get; set; }
    public decimal? TcStatementOriginalTotal { get; set; }
    public decimal? TcFinancingInterest { get; set; }
    public decimal? TcAccruedInterest { get; set; }
    public decimal? TcFinancingVat { get; set; }
    public decimal? TcFinancingStampTax { get; set; }
    public decimal? TcPaidAmount { get; set; }
    public bool TcIsRemainingBalance { get; set; }
    public bool CanReschedule { get; set; }
    public string? ScheduleSourceType { get; set; }
    public long? ScheduleSourceId { get; set; }
    public int ScheduleOriginalDay { get; set; }
}

public class CalendarAccountDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class CalendarAccountBalanceDto
{
    public int AccountId { get; set; }
    public string AccountName { get; set; } = "";
    public decimal Balance { get; set; }
    public bool IsEstimated { get; set; }
    public bool InterestIsEstimated { get; set; }
    public decimal? BalanceWarningThreshold { get; set; }
    public bool HasBalanceWarning { get; set; }
    public decimal DailyInterest { get; set; }
    public decimal AccruedInterest { get; set; }
    public decimal Vat { get; set; }
    public decimal StampTax { get; set; }
}

/// <summary>Suma independiente de todos los días del mes solicitado, en ARS.</summary>
public class CalendarMonthlyInterestDto
{
    public int AccountId { get; set; }
    public string AccountName { get; set; } = "";
    public string PeriodStart { get; set; } = "";
    public string PeriodEnd { get; set; } = "";
    public bool IsEstimated { get; set; }
    public decimal Interest { get; set; }
    public decimal Vat { get; set; }
    public decimal StampTax { get; set; }
    public decimal Total => Interest + Vat + StampTax;
}
