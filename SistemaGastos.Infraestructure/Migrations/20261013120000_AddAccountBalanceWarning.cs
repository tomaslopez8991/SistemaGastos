using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace SistemaGastos.Infraestructure.Migrations;
public partial class AddAccountBalanceWarning : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<decimal>(
        name: "BalanceWarningThreshold", table: "Account", type: "decimal(18,2)", precision: 18, scale: 2,
        nullable: true, defaultValue: -1980000m);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
        name: "BalanceWarningThreshold", table: "Account");
}
