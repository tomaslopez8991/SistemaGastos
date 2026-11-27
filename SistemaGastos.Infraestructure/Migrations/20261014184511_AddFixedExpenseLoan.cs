using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFixedExpenseLoan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LoanID",
                table: "FixedExpense",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FixedExpense_LoanID",
                table: "FixedExpense",
                column: "LoanID",
                unique: true,
                filter: "[LoanID] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_FixedExpense_Loan_LoanID",
                table: "FixedExpense",
                column: "LoanID",
                principalTable: "Loan",
                principalColumn: "ID",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FixedExpense_Loan_LoanID",
                table: "FixedExpense");

            migrationBuilder.DropIndex(
                name: "IX_FixedExpense_LoanID",
                table: "FixedExpense");

            migrationBuilder.DropColumn(
                name: "LoanID",
                table: "FixedExpense");
        }
    }
}
