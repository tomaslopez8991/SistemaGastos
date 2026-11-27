using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Domain.Models
{
    public class Transaction
    {
        [Key]
        public int ID { get; set; }

        [DataType(DataType.Date)]
        [DisplayFormat(ApplyFormatInEditMode = true, DataFormatString = "{0:dd/MM/yyyy}")]
        public DateTime Date { get; set; }

        public string Description { get; set; }

        [Display(Name = "Amount")]
        [DisplayFormat(DataFormatString = "{0:C}")]
        public decimal Amount { get; set; }

        //Foreign keys
        public int? LoanID { get; set; }
        public int? LoanInstallmentNumber { get; set; }
        public virtual Loan? Loan { get; set; }
        public int AccountID { get; set; }
        public int CategoryID { get; set; }
        public int? FixedExpenseID { get; set; }
        public int? FixedIncomeID { get; set; }

        [ForeignKey("AccountID")]
        public virtual Account? Account { get; set; }

        [ForeignKey("CategoryID")]
        public virtual Category? Category { get; set; }

        [ForeignKey("FixedExpenseID")]
        public virtual FixedExpense? FixedExpense { get; set; }

        public string? PersonCollectionYearMonth { get; set; }
        public int? PersonID { get; set; }
        public decimal? PersonPercentage { get; set; }
        [ForeignKey("PersonID")]
        public virtual Person? Person { get; set; }
        [ForeignKey("FixedIncomeID")]
        public virtual FixedIncome? FixedIncome { get; set; }
    }
}
