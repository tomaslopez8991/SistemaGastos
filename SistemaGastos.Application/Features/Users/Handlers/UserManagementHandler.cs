using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Users.Commands;
using SistemaGastos.Application.Features.Users.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Users.Handlers;

public class UserManagementHandler(
    IApplicationDbContext context,
    IEmailSender emailSender,
    IEmailTemplateHelper templateHelper,
    ICurrentUserService currentUser) :
    IRequestHandler<UpdateUserProfileCommand, bool>,
    IRequestHandler<ChangeUserPasswordCommand, bool>,
    IRequestHandler<ToggleUserStatusCommand, bool>,
    IRequestHandler<SetUserRoleCommand, bool>,
    IRequestHandler<SetUserDeletedCommand, bool>,
    IRequestHandler<ResendUserConfirmationCommand, bool>,
    IRequestHandler<GetAllUsersQuery, List<AdminUserDto>>,
    IRequestHandler<GetUserProfileQuery, Login?>
{
    public async Task<bool> Handle(UpdateUserProfileCommand request, CancellationToken ct)
    {
        var id = OwnershipGuard.RequireUser(currentUser);
        if (request.Id != id) throw new UnauthorizedAccessException("Acceso denegado.");
        var email = SecurityHelper.NormalizeEmail(request.Email);
        await using var transaction = await context.BeginSerializableTransactionAsync(ct);
        var user = await context.Login.FirstOrDefaultAsync(u => u.ID == id && !u.IsDeleted && u.Active, ct);
        if (user == null || !SecurityHelper.VerifyPassword(request.CurrentPassword, user.Password, out _)) return false;
        if (email == user.Email.ToLowerInvariant()) return true;
        if (await context.Login.AnyAsync(u => !u.IsDeleted && u.ID != id && (u.Email.ToLower() == email || u.PendingEmail == email), ct))
            throw new FluentValidation.ValidationException("No se puede usar ese correo.");
        var token = EmailConfirmationTokenHelper.CreateToken();
        var link = $"{request.OriginUrl.TrimEnd('/')}/Auth/ConfirmEmail?token={Uri.EscapeDataString(token)}";
        var body = await templateHelper.GetTemplateAsync("ConfirmarEmail.html", new() {
            ["NombreUsuario"] = System.Net.WebUtility.HtmlEncode(user.Username), ["LinkConfirmacion"] = link, ["Vencimiento"] = "24 horas" });
        // The current address remains valid until its replacement has been verified.
        await emailSender.SendEmailAsync(email, "Confirmá tu nuevo correo en SistemaGastos", body);
        user.PendingEmail = email; user.EmailConfirmationTokenHash = EmailConfirmationTokenHelper.Hash(token);
        user.EmailConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24);
        await context.SaveChangesAsync(ct); if (transaction != null) await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<bool> Handle(ChangeUserPasswordCommand request, CancellationToken ct)
    {
        var id = OwnershipGuard.RequireUser(currentUser);
        if (request.UserId != id) throw new UnauthorizedAccessException("Acceso denegado.");
        SecurityHelper.ValidateNewPassword(request.NewPassword);
        var user = await context.Login.FirstOrDefaultAsync(u => u.ID == id && !u.IsDeleted && u.Active, ct);
        if (user == null || !SecurityHelper.VerifyPassword(request.CurrentPassword, user.Password, out _)) return false;
        user.Password = SecurityHelper.HashPassword(request.NewPassword);
        user.SessionVersion = Guid.NewGuid().ToString("N");
        user.ResetToken = null; user.ResetTokenExpiry = null;
        user.PendingEmail = null; user.EmailConfirmationTokenHash = null; user.EmailConfirmationTokenExpiry = null;
        await context.SaveChangesAsync(ct); return true;
    }

    public async Task<bool> Handle(ToggleUserStatusCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        if (request.UserId == currentUser.UserId) return false;
        var user = await context.Login.FindAsync([request.UserId], cancellationToken);
        if (user == null || user.IsDeleted || request.IsActive && !user.EmailConfirmed) return false;

        user.Active = request.IsActive;
        user.SessionVersion = Guid.NewGuid().ToString("N");
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Handle(SetUserRoleCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        var role = request.Role.Trim();
        if (role is not ("Admin" or "User")) return false;

        if (request.UserId == currentUser.UserId) return false;
        var user = await context.Login.FindAsync([request.UserId], cancellationToken);
        if (user == null || user.IsDeleted) return false;

        user.Role = role;
        user.SessionVersion = Guid.NewGuid().ToString("N");
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Handle(SetUserDeletedCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        if (request.UserId == currentUser.UserId) return false;
        var user = await context.Login.FindAsync([request.UserId], cancellationToken);
        if (user == null) return false;

        user.IsDeleted = request.IsDeleted;
        user.SessionVersion = Guid.NewGuid().ToString("N");
        user.DeletedAt = request.IsDeleted ? DateTime.UtcNow : null;
        user.Active = !request.IsDeleted && user.EmailConfirmed;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Handle(ResendUserConfirmationCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        if (request.UserId == currentUser.UserId) return false;
        var user = await context.Login.FindAsync([request.UserId], cancellationToken);
        if (user == null || user.IsDeleted || user.EmailConfirmed) return false;

        var token = EmailConfirmationTokenHelper.CreateToken();
        var confirmationUrl = $"{request.OriginUrl.TrimEnd('/')}/Auth/ConfirmEmail?token={Uri.EscapeDataString(token)}";
        var body = await templateHelper.GetTemplateAsync("ConfirmarEmail.html", new()
        {
            ["NombreUsuario"] = System.Net.WebUtility.HtmlEncode(user.Username),
            ["LinkConfirmacion"] = confirmationUrl,
            ["Vencimiento"] = "24 horas"
        });
        await emailSender.SendEmailAsync(user.Email, "Confirmá tu cuenta en SistemaGastos", body);

        user.EmailConfirmationTokenHash = EmailConfirmationTokenHelper.Hash(token);
        user.EmailConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24);
        user.ConfirmationEmailSentAt = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<List<AdminUserDto>> Handle(GetAllUsersQuery request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        return await context.Login
            .AsNoTracking()
            .Where(x => x.Username != request.CurrentUsername)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new AdminUserDto(
                x.ID,
                x.Username,
                x.Email,
                x.Role ?? "User",
                x.Active,
                x.EmailConfirmed,
                x.CreatedAt,
                x.IsDeleted,
                x.DeletedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<Login?> Handle(GetUserProfileQuery request, CancellationToken cancellationToken)
    {
        return await context.Login
            .FirstOrDefaultAsync(x => x.ID == currentUser.UserId && x.Username == request.Username && !x.IsDeleted, cancellationToken);
    }
}
