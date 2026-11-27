using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonStatementCollectionPeriods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PersonCollectionYearMonth",
                table: "Transaction",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatementYearMonth",
                table: "FixedIncome",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CollectionYearMonth",
                table: "CreditCardTransactionCobro",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PersonCollectionYearMonth",
                table: "Transaction");

            migrationBuilder.DropColumn(
                name: "StatementYearMonth",
                table: "FixedIncome");

            migrationBuilder.DropColumn(
                name: "CollectionYearMonth",
                table: "CreditCardTransactionCobro");
        }
    }
}
