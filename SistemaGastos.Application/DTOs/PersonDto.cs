namespace SistemaGastos.Application.DTOs;

public class PersonDto
{
    public bool UpdateDiscountPlan { get; set; }
    public bool UpdateCollectionSettings { get; set; }
    public int ID { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public int? CollectionDay { get; set; }
    public decimal? DiscountAmount { get; set; }
    public string? CollectionFrom { get; set; }
    public int? DiscountInstallments { get; set; }
    public string? DiscountStartYearMonth { get; set; }
    public string? DiscountDescription { get; set; }

}

public class PersonAccountItemDto
{
    public string? CollectionYearMonth { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal OriginalAmount { get; set; }
    public decimal Amount { get; set; }
    public string AmountFmt { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string TypeLabel { get; set; } = string.Empty;
    public decimal Percentage { get; set; } = 100;
    public DateTime Date { get; set; }
    public string DateFmt { get; set; } = string.Empty;
    public int? TransactionID { get; set; }
    public bool IsCobrado { get; set; }
}

public class PersonAccountDto
{
    public decimal? DiscountTotalAmount { get; set; }
    public int DiscountInstallmentNumber { get; set; }
    public int DiscountRemainingInstallments { get; set; }
    public string? DiscountDetails { get; set; }
    public string? StatementYearMonth { get; set; }
    public string? CollectionYearMonth { get; set; }
    public int PersonID { get; set; }
    public string PersonName { get; set; } = string.Empty;
    public decimal TotalOwed { get; set; }
    public string TotalOwedFmt { get; set; } = string.Empty;
    public decimal DiscountAmount { get; set; }
    public string DiscountAmountFmt { get; set; } = string.Empty;
    public decimal NetOwed { get; set; }
    public string NetOwedFmt { get; set; } = string.Empty;
    public int? CollectionDay { get; set; }
    public string? CollectionFrom { get; set; }
    public int? DiscountInstallments { get; set; }
    public string? DiscountStartYearMonth { get; set; }
    public string? DiscountDescription { get; set; }

    public bool IsCollectedThisMonth { get; set; }
    public List<PersonAccountItemDto> Items { get; set; } = new();
}
