using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Auth.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
namespace SistemaGastos.Application.Features.Auth.Handlers;
public class ResetPasswordHandler(IApplicationDbContext db) : IRequestHandler<ResetPasswordCommand,bool>
{
    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        SecurityHelper.ValidateNewPassword(request.NewPassword);
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 128) return false;
        var hash = EmailConfirmationTokenHelper.Hash(request.Token);
        await using var transaction = await db.BeginSerializableTransactionAsync(ct);
        var user = await db.Login.FirstOrDefaultAsync(u => u.ResetToken == hash && !u.IsDeleted && u.Active && u.EmailConfirmed, ct);
        if (user == null || !user.ResetTokenExpiry.HasValue || user.ResetTokenExpiry <= DateTime.UtcNow) return false;
        user.Password = SecurityHelper.HashPassword(request.NewPassword); user.SessionVersion = Guid.NewGuid().ToString("N");
        user.ResetToken = null; user.ResetTokenExpiry = null; user.FailedLoginAttempts = 0; user.LockoutUntilUtc = null;
        user.PendingEmail = null; user.EmailConfirmationTokenHash = null; user.EmailConfirmationTokenExpiry = null;
        await db.SaveChangesAsync(ct); if (transaction != null) await transaction.CommitAsync(ct); return true;
    }
}
