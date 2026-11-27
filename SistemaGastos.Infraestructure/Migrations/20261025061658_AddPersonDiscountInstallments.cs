using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonDiscountInstallments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DiscountDescription",
                table: "Person",
                type: "nvarchar(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DiscountInstallments",
                table: "Person",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DiscountStartYearMonth",
                table: "Person",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PersonDiscountAmount",
                table: "FixedIncome",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "PersonDiscountDetails",
                table: "FixedIncome",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PersonDiscountGrossAmount",
                table: "FixedIncome",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiscountDescription",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "DiscountInstallments",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "DiscountStartYearMonth",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "PersonDiscountAmount",
                table: "FixedIncome");

            migrationBuilder.DropColumn(
                name: "PersonDiscountDetails",
                table: "FixedIncome");

            migrationBuilder.DropColumn(
                name: "PersonDiscountGrossAmount",
                table: "FixedIncome");
        }
    }
}
