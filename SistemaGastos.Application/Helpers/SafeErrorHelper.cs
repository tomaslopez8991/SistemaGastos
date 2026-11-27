namespace SistemaGastos.Application.Helpers;
public static class SafeErrorHelper
{
    public static string Message(Exception error) => error switch {
        FluentValidation.ValidationException validation => string.Join(" ", validation.Errors.Select(e => e.ErrorMessage).DefaultIfEmpty("Revisá los datos ingresados.")),
        UnauthorizedAccessException => "No tenés acceso al recurso solicitado.",
        KeyNotFoundException => "Recurso no disponible.",
        _ => "No pudimos completar la solicitud. Revisá los datos e intentá nuevamente."
    };
}
