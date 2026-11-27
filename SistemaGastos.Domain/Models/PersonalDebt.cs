namespace SistemaGastos.Domain.Models;

public class PersonalDebt
{
    public int ID { get; set; }
    public int UserID { get; set; }
    public string Creditor { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Principal { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public int? OriginTransactionID { get; set; }
    public string? OriginDescription { get; set; }
    public int AccountID { get; set; }
    public decimal SafetyBuffer { get; set; }
    public int InterestMode { get; set; } // 0 none, 1 simple TNA, 2 compounded daily, 3 fixed amount
    public decimal FixedInterest { get; set; }
    public bool Archived { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public byte[]? RowVersion { get; set; }
    public List<PersonalDebtRate> Rates { get; set; } = new();
    public List<PersonalDebtPayment> Payments { get; set; } = new();
    public List<PersonalDebtPlan> Plans { get; set; } = new();
}

public class PersonalDebtRate
{
    public int ID { get; set; }
    public int PersonalDebtID { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public decimal AnnualRate { get; set; }
}
public class PersonalDebtPlan
{
    public int ID { get; set; }
    public int PersonalDebtID { get; set; }
    public int AccountID { get; set; }
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
    public bool Completed { get; set; }
}
public class PersonalDebtPayment
{
    public int ID { get; set; }
    public int PersonalDebtID { get; set; }
    public int AccountID { get; set; }
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
    public decimal PrincipalPaid { get; set; }
    public decimal InterestPaid { get; set; }
    public int? PlanID { get; set; }
    public Guid RequestKey { get; set; }
    public int TransactionID { get; set; }
    public Transaction? Transaction { get; set; }
}
