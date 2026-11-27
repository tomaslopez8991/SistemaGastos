using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class CardComponentRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "StatementAnnualRate",
                table: "FixedExpense",
                type: "decimal(18,8)",
                precision: 18,
                scale: 8,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(7,3)",
                oldPrecision: 7,
                oldScale: 3,
                oldNullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementAdditionalCharges",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatementMinimumDetails",
                table: "FixedExpense",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementPenaltyInterest",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCashAdvance",
                table: "CreditCardTransaction",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsStatementCharge",
                table: "CreditCardTransaction",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CreditCardConfigurationJson",
                table: "Account",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StatementAdditionalCharges",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "StatementMinimumDetails",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "StatementPenaltyInterest",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "IsCashAdvance",
                table: "CreditCardTransaction");

            migrationBuilder.DropColumn(
                name: "IsStatementCharge",
                table: "CreditCardTransaction");

            migrationBuilder.DropColumn(
                name: "CreditCardConfigurationJson",
                table: "Account");

            migrationBuilder.AlterColumn<decimal>(
                name: "StatementAnnualRate",
                table: "FixedExpense",
                type: "decimal(7,3)",
                precision: 7,
                scale: 3,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,8)",
                oldPrecision: 18,
                oldScale: 8,
                oldNullable: true);
        }
    }
}
