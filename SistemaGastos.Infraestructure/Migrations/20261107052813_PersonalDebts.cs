using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SistemaGastos.Infraestructure.Migrations
{
    /// <inheritdoc />
    public partial class PersonalDebts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PersonalDebt",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserID = table.Column<int>(type: "int", nullable: false),
                    Creditor = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Principal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    StartDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    OriginTransactionID = table.Column<int>(type: "int", nullable: true),
                    OriginDescription = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AccountID = table.Column<int>(type: "int", nullable: false),
                    SafetyBuffer = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    InterestMode = table.Column<int>(type: "int", nullable: false),
                    FixedInterest = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Archived = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDebt", x => x.ID);
                });

            migrationBuilder.CreateTable(
                name: "PersonalDebtPayment",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PersonalDebtID = table.Column<int>(type: "int", nullable: false),
                    AccountID = table.Column<int>(type: "int", nullable: false),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PrincipalPaid = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    InterestPaid = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    PlanID = table.Column<int>(type: "int", nullable: true),
                    RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TransactionID = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDebtPayment", x => x.ID);
                    table.ForeignKey(
                        name: "FK_PersonalDebtPayment_PersonalDebt_PersonalDebtID",
                        column: x => x.PersonalDebtID,
                        principalTable: "PersonalDebt",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonalDebtPayment_Transaction_TransactionID",
                        column: x => x.TransactionID,
                        principalTable: "Transaction",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PersonalDebtPlan",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PersonalDebtID = table.Column<int>(type: "int", nullable: false),
                    AccountID = table.Column<int>(type: "int", nullable: false),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Completed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDebtPlan", x => x.ID);
                    table.ForeignKey(
                        name: "FK_PersonalDebtPlan_PersonalDebt_PersonalDebtID",
                        column: x => x.PersonalDebtID,
                        principalTable: "PersonalDebt",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PersonalDebtRate",
                columns: table => new
                {
                    ID = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PersonalDebtID = table.Column<int>(type: "int", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AnnualRate = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDebtRate", x => x.ID);
                    table.ForeignKey(
                        name: "FK_PersonalDebtRate_PersonalDebt_PersonalDebtID",
                        column: x => x.PersonalDebtID,
                        principalTable: "PersonalDebt",
                        principalColumn: "ID",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebt_UserID_OriginTransactionID",
                table: "PersonalDebt",
                columns: new[] { "UserID", "OriginTransactionID" },
                unique: true,
                filter: "[OriginTransactionID] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtPayment_PersonalDebtID",
                table: "PersonalDebtPayment",
                column: "PersonalDebtID");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtPayment_PlanID",
                table: "PersonalDebtPayment",
                column: "PlanID",
                unique: true,
                filter: "[PlanID] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtPayment_RequestKey",
                table: "PersonalDebtPayment",
                column: "RequestKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtPayment_TransactionID",
                table: "PersonalDebtPayment",
                column: "TransactionID");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtPlan_PersonalDebtID",
                table: "PersonalDebtPlan",
                column: "PersonalDebtID");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDebtRate_PersonalDebtID_EffectiveFrom",
                table: "PersonalDebtRate",
                columns: new[] { "PersonalDebtID", "EffectiveFrom" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PersonalDebtPayment");

            migrationBuilder.DropTable(
                name: "PersonalDebtPlan");

            migrationBuilder.DropTable(
                name: "PersonalDebtRate");

            migrationBuilder.DropTable(
                name: "PersonalDebt");
        }
    }
}
