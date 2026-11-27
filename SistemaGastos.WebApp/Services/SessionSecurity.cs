using System.Security.Claims;
namespace SistemaGastos.WebApp.Services;
public static class SessionSecurity
{
    public static bool IsCurrent(ClaimsPrincipal? principal, bool active, bool deleted, string? role, string version, DateTimeOffset now)
    {
        if (principal?.Identity?.IsAuthenticated != true || !active || deleted || principal.FindFirst(ClaimTypes.Role)?.Value != role) return false;
        var stamp = principal.FindFirst("SessionVersion")?.Value;
        if (stamp == null || stamp != version) return false;
        return long.TryParse(principal.FindFirst("SessionStartedUtc")?.Value, out var epoch)
            && epoch <= now.ToUnixTimeSeconds() && now.ToUnixTimeSeconds() - epoch <= 12 * 60 * 60;
    }
}
