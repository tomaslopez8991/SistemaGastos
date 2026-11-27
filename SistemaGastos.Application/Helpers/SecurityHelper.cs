using System.Security.Cryptography;
using System.Text;
using System.ComponentModel.DataAnnotations;
namespace SistemaGastos.Application.Helpers;

public static class SecurityHelper
{
    private const int Iterations = 600_000;
    public static void ValidateNewPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12 || password.Length > 128)
            throw new FluentValidation.ValidationException("La contraseña debe tener entre 12 y 128 caracteres.");
    }
    public static string NormalizeEmail(string? email)
    {
        var value = email?.Trim().ToLowerInvariant() ?? "";
        if (value.Length > 100 || !new EmailAddressAttribute().IsValid(value) || string.IsNullOrEmpty(value))
            throw new FluentValidation.ValidationException("Ingresá un correo válido de hasta 100 caracteres.");
        return value;
    }
    public static string HashPassword(string password)
    {
        ValidateNewPassword(password);
        return UpgradePassword(password);
    }
    public static bool VerifyPassword(string? password, string? stored, out bool needsUpgrade)
    {
        needsUpgrade = false;
        if (string.IsNullOrWhiteSpace(password) || password.Length > 128 || string.IsNullOrEmpty(stored)) return false;
        try
        {
            if (stored.StartsWith("PBKDF2$", StringComparison.Ordinal))
            {
                var parts = stored.Split('$');
                if (parts.Length != 4 || !int.TryParse(parts[1], out var count) || count < 100_000 || count > 2_000_000) return false;
                var salt = Convert.FromBase64String(parts[2]); var expected = Convert.FromBase64String(parts[3]);
                if (salt.Length != 16 || expected.Length != 32) return false;
                var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, count, HashAlgorithmName.SHA256, 32);
                var valid = CryptographicOperations.FixedTimeEquals(actual, expected);
                needsUpgrade = valid && count < Iterations; return valid;
            }
            if (stored.Length != 64) return false;
            var legacy = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            var match = CryptographicOperations.FixedTimeEquals(legacy, Convert.FromHexString(stored));
            needsUpgrade = match; return match;
        }
        catch (FormatException) { return false; }
    }
    // Legacy passwords shorter than the new policy can be upgraded without locking their owners out.
    internal static string UpgradePassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"PBKDF2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
}
