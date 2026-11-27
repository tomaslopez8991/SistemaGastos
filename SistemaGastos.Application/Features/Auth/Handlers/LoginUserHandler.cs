using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Auth.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
namespace SistemaGastos.Application.Features.Auth.Handlers;
public class LoginUserHandler(IApplicationDbContext context) : IRequestHandler<LoginUserQuery, Domain.Models.Login?>
{
    private static readonly string DummyHash = SecurityHelper.UpgradePassword("dummy-not-a-real-account");
    public async Task<Domain.Models.Login?> Handle(LoginUserQuery request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 50 || request.Password == null || request.Password.Length > 128) return null;
        var name = request.Username.Trim();
        var user = await context.Login.FirstOrDefaultAsync(u => u.Username == name && !u.IsDeleted, ct);
        if (user == null) { SecurityHelper.VerifyPassword(request.Password, DummyHash, out _); return null; }
        if (user.LockoutUntilUtc > DateTime.UtcNow) return null;
        if (!SecurityHelper.VerifyPassword(request.Password, user.Password, out var upgrade))
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= 5) { user.LockoutUntilUtc = DateTime.UtcNow.AddMinutes(15); user.FailedLoginAttempts = 0; }
            await context.SaveChangesAsync(ct); return null;
        }
        user.FailedLoginAttempts = 0; user.LockoutUntilUtc = null;
        if (upgrade) user.Password = SecurityHelper.UpgradePassword(request.Password);
        await context.SaveChangesAsync(ct);
        return user;
    }
}
