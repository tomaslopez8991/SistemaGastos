using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLoanProjection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LoanID",
                table: "Transaction",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LoanInstallmentNumber",
                table: "Transaction",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LoanID",
                table: "TmpTransaction",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LoanInstallmentNumber",
                table: "TmpTransaction",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Loan",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserID = table.Column<int>(type: "int", nullable: false),
                    AccountID = table.Column<int>(type: "int", nullable: false),
                    CategoryID = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    OriginalPrincipal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    InstallmentAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalInstallments = table.Column<int>(type: "int", nullable: false),
                    PaidInstallments = table.Column<int>(type: "int", nullable: false),
                    PaymentDay = table.Column<int>(type: "int", nullable: false),
                    PayoffAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    PayoffQuoteDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SettledAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Loan", x => x.ID);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Transaction_LoanID_LoanInstallmentNumber",
                table: "Transaction",
                columns: new[] { "LoanID", "LoanInstallmentNumber" },
                unique: true,
                filter: "[LoanID] IS NOT NULL AND [LoanInstallmentNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TmpTransaction_LoanID_LoanInstallmentNumber",
                table: "TmpTransaction",
                columns: new[] { "LoanID", "LoanInstallmentNumber" },
                unique: true,
                filter: "[LoanID] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Loan_UserID",
                table: "Loan",
                column: "UserID");

            migrationBuilder.AddForeignKey(
                name: "FK_TmpTransaction_Loan_LoanID",
                table: "TmpTransaction",
                column: "LoanID",
                principalTable: "Loan",
                principalColumn: "ID",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transaction_Loan_LoanID",
                table: "Transaction",
                column: "LoanID",
                principalTable: "Loan",
                principalColumn: "ID",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TmpTransaction_Loan_LoanID",
                table: "TmpTransaction");

            migrationBuilder.DropForeignKey(
                name: "FK_Transaction_Loan_LoanID",
                table: "Transaction");

            migrationBuilder.DropTable(
                name: "Loan");

            migrationBuilder.DropIndex(
                name: "IX_Transaction_LoanID_LoanInstallmentNumber",
                table: "Transaction");

            migrationBuilder.DropIndex(
                name: "IX_TmpTransaction_LoanID_LoanInstallmentNumber",
                table: "TmpTransaction");

            migrationBuilder.DropColumn(
                name: "LoanID",
                table: "Transaction");

            migrationBuilder.DropColumn(
                name: "LoanInstallmentNumber",
                table: "Transaction");

            migrationBuilder.DropColumn(
                name: "LoanID",
                table: "TmpTransaction");

            migrationBuilder.DropColumn(
                name: "LoanInstallmentNumber",
                table: "TmpTransaction");
        }
    }
}
