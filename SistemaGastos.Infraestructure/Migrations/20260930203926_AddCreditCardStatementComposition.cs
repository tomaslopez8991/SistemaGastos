using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCreditCardStatementComposition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "StatementAnnualRate",
                table: "FixedExpense",
                type: "decimal(7,3)",
                precision: 7,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementPurchases",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementStampRate",
                table: "FixedExpense",
                type: "decimal(7,3)",
                precision: 7,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementVatRate",
                table: "FixedExpense",
                type: "decimal(7,3)",
                precision: 7,
                scale: 3,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StatementAnnualRate",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "StatementPurchases",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "StatementStampRate",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "StatementVatRate",
                table: "FixedExpense");
        }
    }
}
