using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SistemaGastos.Data;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20260822120000_AddCreditCardGroupName")]
public class AddCreditCardGroupName : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CreditCardGroupName",
            table: "Account",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CreditCardGroupName",
            table: "Account");
    }
}
