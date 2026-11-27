using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Auth.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.Auth.Handlers;

public class ConfirmEmailHandler(IApplicationDbContext context)
    : IRequestHandler<ConfirmEmailCommand, bool>
{
    public async Task<bool> Handle(ConfirmEmailCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 128) return false;

        await using var transaction = await context.BeginSerializableTransactionAsync(cancellationToken);
        var tokenHash = EmailConfirmationTokenHelper.Hash(request.Token);
        var user = await context.Login.FirstOrDefaultAsync(
            x => x.EmailConfirmationTokenHash == tokenHash,
            cancellationToken);

        if (user == null || user.IsDeleted || (user.EmailConfirmed && user.PendingEmail == null) || !user.EmailConfirmationTokenExpiry.HasValue || user.EmailConfirmationTokenExpiry <= DateTime.UtcNow)
            return false;

        if (user.PendingEmail != null)
        {
            if (!user.Active || await context.Login.AnyAsync(u => u.ID != user.ID && !u.IsDeleted && u.Email.ToLower() == user.PendingEmail, cancellationToken)) return false;
            user.Email = user.PendingEmail; user.PendingEmail = null;
            user.SessionVersion = Guid.NewGuid().ToString("N"); user.ResetToken = null; user.ResetTokenExpiry = null;
        }
        else { user.EmailConfirmed = true; user.Active = true; }
        user.EmailConfirmationTokenHash = null;
        user.EmailConfirmationTokenExpiry = null;
        await context.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

public class ResendConfirmationEmailHandler(
    IApplicationDbContext context,
    IEmailSender emailSender,
    IEmailTemplateHelper templateHelper)
    : IRequestHandler<ResendConfirmationEmailCommand, bool>
{
    public async Task<bool> Handle(ResendConfirmationEmailCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await context.Login.FirstOrDefaultAsync(
            x => x.Email.ToLower() == normalizedEmail,
            cancellationToken);

        // Respuesta neutra para evitar enumeración de usuarios.
        if (user == null || user.IsDeleted || user.EmailConfirmed) return true;
        if (user.ConfirmationEmailSentAt > DateTime.UtcNow.AddMinutes(-2)) return true;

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
}
