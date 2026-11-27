using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;
using SistemaGastos.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options), IApplicationDbContext
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<PersonalDebt>(b => {
            b.Property(x => x.Creditor).HasMaxLength(120);
            b.Property(x => x.Description).HasMaxLength(500);
            b.Property(x => x.OriginDescription).HasMaxLength(500);
            b.Property(x => x.Principal).HasPrecision(18,2);
            b.Property(x => x.FixedInterest).HasPrecision(18,2);
            b.Property(x => x.SafetyBuffer).HasPrecision(18,2);
            b.Property(x => x.RowVersion).IsRowVersion();
            b.HasIndex(x => new { x.UserID, x.OriginTransactionID }).IsUnique().HasFilter("[OriginTransactionID] IS NOT NULL");
            b.HasMany(x => x.Rates).WithOne().HasForeignKey(x => x.PersonalDebtID).OnDelete(DeleteBehavior.Cascade);
            b.HasMany(x => x.Payments).WithOne().HasForeignKey(x => x.PersonalDebtID).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(x => x.Plans).WithOne().HasForeignKey(x => x.PersonalDebtID).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PersonalDebtRate>(b => {
            b.Property(x => x.AnnualRate).HasPrecision(9,4);
            b.HasIndex(x => new { x.PersonalDebtID, x.EffectiveFrom }).IsUnique();
        });
        modelBuilder.Entity<PersonalDebtPayment>(b => {
            b.Property(x => x.Amount).HasPrecision(18,2);
            b.Property(x => x.PrincipalPaid).HasPrecision(18,2);
            b.Property(x => x.InterestPaid).HasPrecision(18,2);
            b.HasOne(x => x.Transaction).WithMany().HasForeignKey(x => x.TransactionID).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.RequestKey).IsUnique();
            b.HasIndex(x => x.PlanID).IsUnique().HasFilter("[PlanID] IS NOT NULL");
        });
        modelBuilder.Entity<PersonalDebtPlan>(b => b.Property(x => x.Amount).HasPrecision(18,2));

        modelBuilder.Entity<Transaction>().Property(x => x.PersonCollectionYearMonth).HasMaxLength(7);
        modelBuilder.Entity<CreditCardTransactionCobro>().Property(x => x.CollectionYearMonth).HasMaxLength(7);
        modelBuilder.Entity<FixedIncome>().Property(x => x.StatementYearMonth).HasMaxLength(7);
        modelBuilder.Entity<Person>().Property(x => x.DiscountAmount).HasPrecision(18, 2);
        modelBuilder.Entity<Person>().Property(x => x.DiscountStartYearMonth).HasMaxLength(7);
        modelBuilder.Entity<Person>().Property(x => x.DiscountDescription).HasMaxLength(240);
        modelBuilder.Entity<FixedIncome>().Property(x => x.PersonDiscountGrossAmount).HasPrecision(18, 2);
        modelBuilder.Entity<FixedIncome>().Property(x => x.PersonDiscountAmount).HasPrecision(18, 2);
        modelBuilder.Entity<FixedExpense>().HasOne(x => x.Loan).WithMany().HasForeignKey(x => x.LoanID).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<FixedExpense>().HasIndex(x => x.LoanID).IsUnique().HasFilter("[LoanID] IS NOT NULL");
        modelBuilder.Entity<Loan>(b => {
            b.Property(x => x.Description).HasMaxLength(500);
            b.Property(x => x.Currency).HasMaxLength(4);
            b.Property(x => x.OriginalPrincipal).HasPrecision(18, 2);
            b.Property(x => x.InstallmentAmount).HasPrecision(18, 2);
            b.Property(x => x.PayoffAmount).HasPrecision(18, 2);
            b.Property(x => x.RowVersion).IsRowVersion();
            b.HasIndex(x => x.UserID);
        });
        modelBuilder.Entity<TmpTransaction>().HasOne(x => x.Loan).WithMany().HasForeignKey(x => x.LoanID).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Transaction>().HasOne(x => x.Loan).WithMany().HasForeignKey(x => x.LoanID).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Transaction>().HasIndex(x => new { x.LoanID, x.LoanInstallmentNumber })
            .IsUnique().HasFilter("[LoanID] IS NOT NULL AND [LoanInstallmentNumber] IS NOT NULL");
        modelBuilder.Entity<TmpTransaction>().HasIndex(x => new { x.LoanID, x.LoanInstallmentNumber })
            .IsUnique().HasFilter("[LoanID] IS NOT NULL");
        modelBuilder.Entity<Budget>().Property(b => b.DistributionMode).HasDefaultValue("None");
        modelBuilder.ApplyConfiguration(new FixedIncomeConfiguration());
        modelBuilder.ApplyConfiguration(new AccountInterestSettingConfiguration());
        modelBuilder.ApplyConfiguration(new AccountInterestDailyLogConfiguration());
        modelBuilder.ApplyConfiguration(new AccountInterestMonthlyChargeConfiguration());
        modelBuilder.Entity<Login>(builder =>
        {
            builder.Property(x => x.EmailConfirmed).HasDefaultValue(true);
            builder.Property(x => x.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
            builder.HasIndex(x => x.EmailConfirmationTokenHash)
                .IsUnique()
                .HasFilter("[EmailConfirmationTokenHash] IS NOT NULL");
        });
        modelBuilder.Entity<CreditCardProjectionScenario>(builder =>
        {
            builder.Property(x => x.YearMonth).HasMaxLength(7).IsRequired();
            builder.Property(x => x.CustomAmount).HasPrecision(18, 2);
            builder.Property(x => x.DistributionStrategy).HasDefaultValue(TcDistributionStrategy.Weekdays);
            builder.HasIndex(x => new { x.AccountID, x.YearMonth }).IsUnique();
            builder.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountID).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Account>(builder =>
        {
            builder.Property(x => x.BalanceWarningThreshold).HasPrecision(18, 2);
            builder.Property(x => x.CreditCardGroupName).HasMaxLength(100);
            builder.Property(x => x.TcDistributionStrategy)
                .HasDefaultValue(TcDistributionStrategy.Weekdays)
                .HasSentinel((TcDistributionStrategy)(-1));
            builder.Property(x => x.CreditCardFinancingAnnualRate)
                .HasPrecision(7, 3).HasDefaultValue(77.90m).HasSentinel(-1m);
            builder.Property(x => x.CreditCardFinancingVatRate)
                .HasPrecision(7, 3).HasDefaultValue(21m).HasSentinel(-1m);
            builder.Property(x => x.CreditCardStampTaxRate)
                .HasPrecision(7, 3).HasDefaultValue(1.20m).HasSentinel(-1m);
        });
        modelBuilder.Entity<ProjectionScheduleOverride>(builder =>
        {
            builder.Property(x => x.Amount).HasPrecision(18, 2);
            builder.Property(x => x.SourceType).HasMaxLength(32).IsRequired();
            builder.Property(x => x.YearMonth).HasMaxLength(7).IsRequired();
            builder.HasIndex(x => new { x.UserID, x.SourceType, x.SourceID, x.YearMonth, x.OriginalDay }).IsUnique();
        });

        // FixedExpense tiene dos FKs a Account: AccountID (cuenta de pago) y CreditCardAccountID (TC a saldar).
        // EF necesita configuración explícita para resolver la ambigüedad.
        modelBuilder.Entity<FixedExpense>()
            .HasOne(f => f.Account)
            .WithMany(a => a.FixedExpenses)
            .HasForeignKey(f => f.AccountID)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<FixedExpense>(builder =>
        {
            builder.Property(x => x.StatementMinimumPayment).HasPrecision(18, 2);
            builder.Property(x => x.StatementMinimumEstimatedPercentage).HasPrecision(18, 10);
            builder.Property(x => x.StatementPurchases).HasPrecision(18, 2);
            builder.Property(x => x.PesifiedUsdPrincipal).HasPrecision(18, 2);
            builder.Property(x => x.PesifiedUsdInterest).HasPrecision(18, 2);
            builder.Property(x => x.PesifiedUsdVat).HasPrecision(18, 2);
            builder.Property(x => x.PesifiedUsdStampTax).HasPrecision(18, 2);
            builder.Property(x => x.StatementAnnualRate).HasPrecision(7, 3);
            builder.Property(x => x.StatementVatRate).HasPrecision(7, 3);
            builder.Property(x => x.StatementStampRate).HasPrecision(7, 3);
        });

        modelBuilder.Entity<FixedExpense>()
            .HasOne(f => f.CreditCardAccount)
            .WithMany()
            .HasForeignKey(f => f.CreditCardAccountID)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<FixedExpense>()
            .ToTable("FixedExpense", table =>
            {
                table.HasCheckConstraint("CK_FixedExpense_Amount", "[Amount] >= 0");
                table.HasCheckConstraint("CK_FixedExpense_PaymentDay", "[PaymentDay] >= 1 AND [PaymentDay] <= 31");
            });
        modelBuilder.Entity<FixedExpense>(builder =>
        {
            builder.Property(x => x.StatementAnnualRate).HasPrecision(18,8);
            builder.Property(x => x.StatementPenaltyInterest).HasPrecision(18,2);
            builder.Property(x => x.StatementAdditionalCharges).HasPrecision(18,2);
            builder.Property(x => x.FinancedPrincipal).HasPrecision(18, 2);
            builder.Property(x => x.FinancingInterest).HasPrecision(18, 2);
            builder.Property(x => x.FinancingVat).HasPrecision(18, 2);
            builder.Property(x => x.FinancingStampTax).HasPrecision(18, 2);
        });
    }

    public async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginSerializableTransactionAsync(CancellationToken cancellationToken)
        => Database.IsRelational() ? await Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken) : null;

    public DbSet<PersonalDebt> PersonalDebt { get; set; }
    public DbSet<PersonalDebtRate> PersonalDebtRate { get; set; }
    public DbSet<PersonalDebtPlan> PersonalDebtPlan { get; set; }
    public DbSet<PersonalDebtPayment> PersonalDebtPayment { get; set; }

    public DbSet<Account> Account { get; set; }
    public DbSet<Transaction> Transaction { get; set; }
    public DbSet<Loan> Loan { get; set; }
    public DbSet<TmpTransaction> TmpTransaction { get; set; }
    public DbSet<Category> Category { get; set; }
    public DbSet<TodoTask> TodoTask { get; set; }
    public DbSet<CreditCardTransaction> CreditCardTransaction { get; set; }
    public DbSet<CreditCardTransactionPerson> CreditCardTransactionPerson { get; set; }
    public DbSet<CreditCardTransactionCobro> CreditCardTransactionCobro { get; set; }
    public DbSet<CreditCardProjectionScenario> CreditCardProjectionScenario { get; set; }
    public DbSet<ProjectionScheduleOverride> ProjectionScheduleOverride { get; set; }
    public DbSet<Login> Login { get; set; }
    public DbSet<Budget> Budget { get; set; }
    public DbSet<FixedExpense> FixedExpense { get; set; }
    public DbSet<FixedExpenseHistory> FixedExpenseHistory { get; set; }
    public DbSet<Person> Person { get; set; }
    public DbSet<FixedIncome> FixedIncome { get; set; }
    public DbSet<AccountInterestSetting> AccountInterestSetting { get; set; }
    public DbSet<AccountInterestDailyLog> AccountInterestDailyLog { get; set; }
    public DbSet<AccountInterestMonthlyCharge> AccountInterestMonthlyCharge { get; set; }
    public DbSet<PerformanceLog> PerformanceLog { get; set; }
}
