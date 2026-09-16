using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SistemaGastos.Data;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations;

/// <summary>
/// Repairs databases where the financing migration was recorded before its
/// columns were added to the migration file. Every operation is idempotent.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20260827120000_RepairCreditCardProjectionSchema")]
public class RepairCreditCardProjectionSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF COL_LENGTH('Account', 'CreditCardGroupName') IS NULL
                ALTER TABLE [Account] ADD [CreditCardGroupName] nvarchar(100) NULL;

            IF COL_LENGTH('Account', 'CreditCardFinancingAnnualRate') IS NULL
                ALTER TABLE [Account] ADD [CreditCardFinancingAnnualRate] decimal(7,3) NOT NULL
                    CONSTRAINT [DF_Account_CreditCardFinancingAnnualRate_Repair] DEFAULT 77.900 WITH VALUES;

            IF COL_LENGTH('Account', 'CreditCardFinancingVatRate') IS NULL
                ALTER TABLE [Account] ADD [CreditCardFinancingVatRate] decimal(7,3) NOT NULL
                    CONSTRAINT [DF_Account_CreditCardFinancingVatRate_Repair] DEFAULT 21.000 WITH VALUES;

            IF COL_LENGTH('Account', 'CreditCardStampTaxRate') IS NULL
                ALTER TABLE [Account] ADD [CreditCardStampTaxRate] decimal(7,3) NOT NULL
                    CONSTRAINT [DF_Account_CreditCardStampTaxRate_Repair] DEFAULT 1.200 WITH VALUES;

            IF COL_LENGTH('Account', 'TcDistributionStrategy') IS NULL
                ALTER TABLE [Account] ADD [TcDistributionStrategy] int NOT NULL
                    CONSTRAINT [DF_Account_TcDistributionStrategy_Repair] DEFAULT 1 WITH VALUES;

            IF COL_LENGTH('FixedExpense', 'FinancedPrincipal') IS NULL
                ALTER TABLE [FixedExpense] ADD [FinancedPrincipal] decimal(18,2) NOT NULL
                    CONSTRAINT [DF_FixedExpense_FinancedPrincipal_Repair] DEFAULT 0 WITH VALUES;

            IF COL_LENGTH('FixedExpense', 'FinancingInterest') IS NULL
                ALTER TABLE [FixedExpense] ADD [FinancingInterest] decimal(18,2) NOT NULL
                    CONSTRAINT [DF_FixedExpense_FinancingInterest_Repair] DEFAULT 0 WITH VALUES;

            IF COL_LENGTH('FixedExpense', 'FinancingVat') IS NULL
                ALTER TABLE [FixedExpense] ADD [FinancingVat] decimal(18,2) NOT NULL
                    CONSTRAINT [DF_FixedExpense_FinancingVat_Repair] DEFAULT 0 WITH VALUES;

            IF COL_LENGTH('FixedExpense', 'FinancingStampTax') IS NULL
                ALTER TABLE [FixedExpense] ADD [FinancingStampTax] decimal(18,2) NOT NULL
                    CONSTRAINT [DF_FixedExpense_FinancingStampTax_Repair] DEFAULT 0 WITH VALUES;

            IF COL_LENGTH('FixedExpense', 'RolledOverDate') IS NULL
                ALTER TABLE [FixedExpense] ADD [RolledOverDate] datetime2 NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Deliberately empty: some repaired columns may predate this migration.
    }
}
