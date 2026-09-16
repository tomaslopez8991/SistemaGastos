using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCreditCardFinancingConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "FinancedPrincipal",
                table: "FixedExpense",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "FinancingInterest",
                table: "FixedExpense",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "FinancingStampTax",
                table: "FixedExpense",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "FinancingVat",
                table: "FixedExpense",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTime>(
                name: "RolledOverDate",
                table: "FixedExpense",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditCardFinancingAnnualRate",
                table: "Account",
                type: "decimal(7,3)",
                nullable: false,
                defaultValue: 77.90m);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditCardFinancingVatRate",
                table: "Account",
                type: "decimal(7,3)",
                nullable: false,
                defaultValue: 21m);

            migrationBuilder.AddColumn<decimal>(
                name: "CreditCardStampTaxRate",
                table: "Account",
                type: "decimal(7,3)",
                nullable: false,
                defaultValue: 1.20m);

            migrationBuilder.AddColumn<int>(
                name: "TcDistributionStrategy",
                table: "Account",
                type: "int",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FinancedPrincipal",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "FinancingInterest",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "FinancingStampTax",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "FinancingVat",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "RolledOverDate",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "CreditCardFinancingAnnualRate",
                table: "Account");

            migrationBuilder.DropColumn(
                name: "CreditCardFinancingVatRate",
                table: "Account");

            migrationBuilder.DropColumn(
                name: "CreditCardStampTaxRate",
                table: "Account");

            migrationBuilder.DropColumn(
                name: "TcDistributionStrategy",
                table: "Account");
        }
    }
}
