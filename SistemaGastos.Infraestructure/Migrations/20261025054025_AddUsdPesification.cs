using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUsdPesification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "PesifiedUsdInterest",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PesifiedUsdPrincipal",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PesifiedUsdStampTax",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PesifiedUsdVat",
                table: "FixedExpense",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "UsdPesificationDetails",
                table: "FixedExpense",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PesifiedUsdInterest",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "PesifiedUsdPrincipal",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "PesifiedUsdStampTax",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "PesifiedUsdVat",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "UsdPesificationDetails",
                table: "FixedExpense");
        }
    }
}
