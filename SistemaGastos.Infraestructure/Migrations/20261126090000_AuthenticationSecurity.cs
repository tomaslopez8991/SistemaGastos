using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SistemaGastos.Data;
namespace SistemaGastos.Infraestructure.Migrations;
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261126090000_AuthenticationSecurity")]
public class AuthenticationSecurity : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        b.AddColumn<string>("PendingEmail", "Login", type: "nvarchar(100)", maxLength: 100, nullable: true);
        b.AddColumn<string>("SessionVersion", "Login", type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "");
        b.AddColumn<int>("FailedLoginAttempts", "Login", type: "int", nullable: false, defaultValue: 0);
        b.AddColumn<DateTime>("LockoutUntilUtc", "Login", type: "datetime2", nullable: true);
        b.Sql("UPDATE [PerformanceLog] SET [RequestData] = N'{\"Redacted\":true}' WHERE [RequestData] IS NOT NULL;");
        b.Sql("UPDATE [Login] SET [ResetToken] = NULL, [ResetTokenExpiry] = NULL, [EmailConfirmationTokenHash] = NULL, [EmailConfirmationTokenExpiry] = NULL;");
    }
    protected override void Down(MigrationBuilder b)
    {
        b.DropColumn("PendingEmail", "Login"); b.DropColumn("SessionVersion", "Login");
        b.DropColumn("FailedLoginAttempts", "Login"); b.DropColumn("LockoutUntilUtc", "Login");
    }
}
