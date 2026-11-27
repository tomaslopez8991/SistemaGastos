namespace SistemaGastos.Domain.Enums;

public enum TcDistributionStrategy
{
    Daily = 0,
    Weekdays = 1,
    LumpSumBeforeDueDate = 2,
    LumpSumBeforeClosingDate = 3,
    LumpSumOnClosingDate = 4
}
