namespace SistemaGastos.WebApp.Services;
public static class PublicUrlHelper
{
    public static string GetBaseUrl(HttpContext context, IConfiguration configuration)
    {
        var configured = configuration["Security:PublicBaseUrl"];
        if (Uri.TryCreate(configured, UriKind.Absolute, out var url) && url.Scheme == "https" && string.IsNullOrEmpty(url.UserInfo) && string.IsNullOrEmpty(url.Query) && string.IsNullOrEmpty(url.Fragment))
            return url.AbsoluteUri.TrimEnd('/');
        var env = context.RequestServices.GetRequiredService<IHostEnvironment>();
        if (env.IsDevelopment() && (context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]"))
            return $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}";
        throw new InvalidOperationException("Configurá Security:PublicBaseUrl con la dirección HTTPS pública del sistema.");
    }
}
