using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static partial class CreditCardAccountGroupHelper
{
    public static string GetKey(Account account)
    {
        var value = string.IsNullOrWhiteSpace(account.CreditCardGroupName)
            ? account.Name
            : account.CreditCardGroupName;
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var chars = normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        var tokens = NonAlphaNumericRegex().Replace(new string(chars.ToArray()), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token is not "ars" and not "usd" and not "usdt" and not "pesos" and not "dolares");
        var key = string.Join(' ', tokens);
        return string.IsNullOrWhiteSpace(key) ? $"account:{account.ID}" : key;
    }

    public static string GetDisplayName(IEnumerable<Account> accounts)
    {
        var list = accounts.ToList();
        return list.Select(x => x.CreditCardGroupName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
            ?? list.FirstOrDefault()?.Name
            ?? "Tarjeta de crédito";
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphaNumericRegex();
}
