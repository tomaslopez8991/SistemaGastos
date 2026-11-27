using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure; // Para DatabaseFacade
using SistemaGastos.Domain.Models;
using System.Collections.Generic;

namespace SistemaGastos.Application.Interfaces;

public interface IApplicationDbContext
{
    DbSet<PersonalDebt> PersonalDebt { get; set; }
    DbSet<PersonalDebtRate> PersonalDebtRate { get; set; }
    DbSet<PersonalDebtPlan> PersonalDebtPlan { get; set; }
    DbSet<PersonalDebtPayment> PersonalDebtPayment { get; set; }

    DbSet<Login> Login { get; }
    // Listamos SOLO las tablas que necesitamos tocar desde la lógica
    DbSet<CreditCardTransaction> CreditCardTransaction { get; }
    DbSet<CreditCardTransactionPerson> CreditCardTransactionPerson { get; set; }
    DbSet<CreditCardTransactionCobro> CreditCardTransactionCobro { get; set; }
    DbSet<CreditCardProjectionScenario> CreditCardProjectionScenario { get; set; }
    DbSet<ProjectionScheduleOverride> ProjectionScheduleOverride { get; set; }
    DbSet<Transaction> Transaction { get; }
    DbSet<Loan> Loan { get; }
    DbSet<TmpTransaction> TmpTransaction { get; }
    DbSet<Account> Account { get; }
    DbSet<Category> Category { get; }
    DbSet<FixedExpense> FixedExpense { get; set; }
    DbSet<FixedExpenseHistory> FixedExpenseHistory { get; set; }
    DbSet<FixedIncome> FixedIncome { get; set; }
    DbSet<TodoTask> TodoTask { get; set; }
    DbSet<Budget> Budget { get; set; }
    DbSet<Person> Person { get; set; }
    DbSet<AccountInterestSetting> AccountInterestSetting { get; set; }
    DbSet<AccountInterestDailyLog> AccountInterestDailyLog { get; set; }
    DbSet<AccountInterestMonthlyCharge> AccountInterestMonthlyCharge { get; set; }
    DbSet<PerformanceLog> PerformanceLog { get; set; }

    // Métodos esenciales
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    // Para poder usar transacciones (BeginTransactionAsync)
    Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginSerializableTransactionAsync(CancellationToken cancellationToken);
    DatabaseFacade Database { get; }
}
