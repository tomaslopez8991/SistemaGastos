using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.CreditCardTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Application.Features.CreditCardTransactions.Handlers;

public partial class CompareCreditCardStatementHandler(IApplicationDbContext context)
    : IRequestHandler<CompareCreditCardStatementQuery, CreditCardStatementComparisonDto>
{
    private sealed record BankItem(
        DateTime Date, string Description, decimal Amount, string Currency,
        int? ActualInstallment, int? Installments, string? Voucher, bool IsPending);
    private sealed record BankEntry(int Index, BankItem Item);
    private sealed record ParsedStatement(
        List<BankItem> Items, string? CardReference, DateTime? ClosingDate, DateTime? DueDate,
        decimal DeclaredTotalArs, decimal DeclaredTotalUsd);
    private sealed record SystemItem(
        int ID, int AccountID, DateTime TransactionDate, string Description, decimal Amount,
        string Currency, string AccountName, int? ActualInstallment, int? Installments);
    private sealed record MatchCandidate(
        BankEntry Bank, SystemItem System, int Score, int DescriptionScore, int AmountScore,
        int InstallmentScore, int DateScore, List<string> Reasons);

    public async Task<CreditCardStatementComparisonDto> Handle(
        CompareCreditCardStatementQuery request,
        CancellationToken cancellationToken)
    {
        var account = await context.Account.AsNoTracking().FirstOrDefaultAsync(a =>
            a.ID == request.AccountID && a.UserID == request.UserID
            && a.Type == AccountType.TarjetaCredito, cancellationToken)
            ?? throw new InvalidOperationException("La tarjeta seleccionada no existe.");

        var allCardAccounts = await context.Account.AsNoTracking()
            .Where(a => a.UserID == request.UserID && a.Type == AccountType.TarjetaCredito)
            .ToListAsync(cancellationToken);
        var groupKey = CreditCardAccountGroupHelper.GetKey(account);
        var groupAccounts = allCardAccounts
            .Where(a => CreditCardAccountGroupHelper.GetKey(a) == groupKey)
            .ToList();
        var accountByCurrency = groupAccounts
            .GroupBy(a => a.Currency.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        var parsed = ParseWorkbook(request.FileContent);
        var bankItems = parsed.Items;
        if (bankItems.Count == 0)
            throw new InvalidOperationException("El archivo no contiene consumos reconocibles.");

        var groupAccountIds = groupAccounts.Select(a => a.ID).ToList();
        var systemItems = await context.CreditCardTransaction
            .AsNoTracking()
            .Where(t => groupAccountIds.Contains(t.AccountID) && t.Account!.UserID == request.UserID)
            .Select(t => new SystemItem(t.ID, t.AccountID, t.TransactionDate, t.Description, t.Amount,
                t.Account!.Currency, t.Account.Name, t.ActualInstallment, t.Installments))
            .ToListAsync(cancellationToken);

        var unmatchedSystem = systemItems.ToDictionary(x => x.ID);
        var bankEntries = bankItems.Select((item, index) => new BankEntry(index, item)).ToList();
        var unmatchedBank = bankEntries.ToDictionary(x => x.Index);
        var matched = new List<CreditCardStatementItemDto>();
        var review = new List<CreditCardStatementItemDto>();
        var bankOnly = new List<CreditCardStatementItemDto>();

        var candidates = bankEntries
            .SelectMany(bank => systemItems
                .Where(system => system.Currency.Equals(bank.Item.Currency, StringComparison.OrdinalIgnoreCase))
                .Select(system => BuildCandidate(bank, system))
                .Where(candidate => candidate is not null)
                .Select(candidate => candidate!))
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.AmountScore)
            .ThenByDescending(candidate => candidate.DescriptionScore)
            .ThenBy(candidate => Math.Abs((candidate.Bank.Item.Date - candidate.System.TransactionDate).Days))
            .ToList();

        foreach (var candidate in candidates)
        {
            if (!unmatchedBank.ContainsKey(candidate.Bank.Index) || !unmatchedSystem.ContainsKey(candidate.System.ID))
                continue;

            unmatchedBank.Remove(candidate.Bank.Index);
            unmatchedSystem.Remove(candidate.System.ID);
            accountByCurrency.TryGetValue(candidate.Bank.Item.Currency.ToUpperInvariant(), out var targetAccount);
            var dto = ToDto(candidate, targetAccount?.ID, targetAccount?.Name);
            if (candidate.Score >= 85 && candidate.AmountScore >= 90
                && candidate.DescriptionScore >= 65 && candidate.InstallmentScore > 0)
                matched.Add(dto);
            else
                review.Add(dto);
        }

        bankOnly.AddRange(unmatchedBank.Values.OrderBy(x => x.Item.Date).Select(entry =>
        {
            var bank = entry.Item;
            accountByCurrency.TryGetValue(bank.Currency.ToUpperInvariant(), out var targetAccount);
            return ToDto(bank, null, targetAccount?.ID, targetAccount?.Name, null);
        }));

        var systemOnly = unmatchedSystem.Values
            .OrderByDescending(x => x.TransactionDate)
            .Select(x => new CreditCardStatementItemDto(
                x.ID, x.AccountID, x.AccountName, x.TransactionDate, x.Description, x.Amount, x.Currency,
                x.ActualInstallment, x.Installments, null, false))
            .ToList();

        return new CreditCardStatementComparisonDto(
            CreditCardAccountGroupHelper.GetDisplayName(groupAccounts),
            parsed.CardReference,
            parsed.ClosingDate,
            parsed.DueDate,
            bankItems.Count,
            systemItems.Count,
            parsed.DeclaredTotalArs,
            parsed.DeclaredTotalUsd,
            systemItems.Where(x => x.Currency == "ARS").Sum(x => x.Amount),
            systemItems.Where(x => x.Currency == "USD").Sum(x => x.Amount),
            matched, review, bankOnly, systemOnly);
    }

    private static CreditCardStatementItemDto ToDto(
        BankItem item, int? id, int? targetAccountID, string? targetAccountName, string? systemDescription) =>
        new(id, targetAccountID, targetAccountName, item.Date, item.Description, item.Amount, item.Currency,
            item.ActualInstallment, item.Installments, item.Voucher, item.IsPending, systemDescription);

    private static CreditCardStatementItemDto ToDto(
        MatchCandidate candidate, int? targetAccountID, string? targetAccountName) =>
        new(candidate.System.ID, targetAccountID ?? candidate.System.AccountID,
            targetAccountName ?? candidate.System.AccountName, candidate.Bank.Item.Date,
            candidate.Bank.Item.Description, candidate.Bank.Item.Amount, candidate.Bank.Item.Currency,
            candidate.Bank.Item.ActualInstallment, candidate.Bank.Item.Installments, candidate.Bank.Item.Voucher,
            candidate.Bank.Item.IsPending, candidate.System.Description, candidate.System.TransactionDate,
            candidate.System.Amount, candidate.System.ActualInstallment, candidate.System.Installments,
            candidate.Score, candidate.Score >= 85 ? "Alta" : candidate.Score >= 70 ? "Media" : "Baja",
            candidate.Reasons);

    private static MatchCandidate? BuildCandidate(BankEntry bankEntry, SystemItem system)
    {
        var bank = bankEntry.Item;
        var descriptionScore = DescriptionScore(system.Description, bank.Description);
        var amountScore = AmountScore(system.Amount, bank.Amount);
        var installmentScore = InstallmentScore(
            system.ActualInstallment, system.Installments, bank.ActualInstallment, bank.Installments);
        var dateScore = DateScore(system.TransactionDate, bank.Date);

        var hasStrongInstallmentMatch = bank.ActualInstallment.HasValue
            && system.ActualInstallment == bank.ActualInstallment
            && (system.Installments ?? 1) == (bank.Installments ?? 1);
        var score = (int)Math.Round(descriptionScore * 0.40m + amountScore * 0.35m
            + installmentScore * 0.15m + dateScore * 0.10m);
        if (dateScore == 0 || amountScore < 55
            || (descriptionScore < 45 && !hasStrongInstallmentMatch) || score < 58)
            return null;

        var reasons = new List<string>
        {
            $"Descripción {descriptionScore}%",
            $"Importe {amountScore}%",
            $"Cuotas {installmentScore}%",
            $"Fecha {dateScore}%"
        };
        return new MatchCandidate(bankEntry, system, score, descriptionScore, amountScore,
            installmentScore, dateScore, reasons);
    }

    private static int AmountScore(decimal system, decimal bank)
    {
        var difference = Math.Abs(system - bank);
        if (difference <= 0.01m) return 100;
        var relative = difference / Math.Max(Math.Abs(bank), 1m);
        if (difference <= 1m || relative <= 0.001m) return 98;
        if (difference <= 50m || relative <= 0.005m) return 90;
        if (difference <= 500m || relative <= 0.02m) return 75;
        return relative <= 0.05m ? 55 : 0;
    }

    private static int InstallmentScore(int? systemActual, int? systemTotal, int? bankActual, int? bankTotal)
    {
        if (!bankActual.HasValue && !systemActual.HasValue) return 80;
        if (!bankActual.HasValue || !systemActual.HasValue) return 55;
        if (systemActual == bankActual && (systemTotal ?? 1) == (bankTotal ?? 1)) return 100;
        if ((systemTotal ?? 1) == (bankTotal ?? 1)) return 45;
        return 0;
    }

    private static int DateScore(DateTime system, DateTime bank) => Math.Abs((system.Date - bank.Date).Days) switch
    {
        0 => 100,
        1 => 90,
        <= 3 => 75,
        <= 7 => 55,
        _ => 0
    };

    private static int DescriptionScore(string system, string bank)
    {
        var left = Normalize(system);
        var right = Normalize(bank);
        if (left == right) return 100;
        if (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal)) return 92;
        var leftTokens = left.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var rightTokens = right.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (leftTokens.Count == 0 || rightTokens.Count == 0) return 0;
        var tokenScore = 100m * leftTokens.Intersect(rightTokens).Count() / Math.Max(leftTokens.Count, rightTokens.Count);
        var characterScore = SimilarityScore(left, right);
        return (int)Math.Round(Math.Max(tokenScore, characterScore));
    }

    private static decimal SimilarityScore(string left, string right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var i = 1; i <= left.Length; i++)
        {
            var current = new int[right.Length + 1];
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            previous = current;
        }
        return 100m * (1m - (decimal)previous[right.Length] / Math.Max(left.Length, right.Length));
    }

    private static string Normalize(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var chars = normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
        return NonAlphaNumericRegex().Replace(new string(chars.ToArray()), " ").Trim();
    }

    private static ParsedStatement ParseWorkbook(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Sum(entry => entry.Length) > 25 * 1024 * 1024)
                throw new InvalidOperationException("El contenido del archivo supera el tamaño permitido.");
            var sharedStrings = ReadSharedStrings(archive);
            var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml")
                ?? throw new InvalidOperationException("No se encontró la hoja de consumos.");
            if (sheetEntry.Length > 15 * 1024 * 1024)
                throw new InvalidOperationException("La hoja de consumos es demasiado grande.");
            using var sheetStream = sheetEntry.Open();
            var sheet = XDocument.Load(sheetStream);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = sheet.Descendants(ns + "row")
                .Select(row => row.Elements(ns + "c").ToDictionary(
                    cell => ColumnName((string?)cell.Attribute("r") ?? string.Empty),
                    cell => ReadCell(cell, sharedStrings, ns)))
                .ToList();

            DateTime? ParseDate(string? value) => DateTime.TryParseExact(
                value?.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) ? date : null;

            var closingDate = rows.Count > 5 && rows[5].TryGetValue("A", out var closing) ? ParseDate(closing) : null;
            var dueDate = rows.Count > 5 && rows[5].TryGetValue("B", out var due) ? ParseDate(due) : null;
            var items = new List<BankItem>();
            decimal declaredTotalArs = 0m;
            decimal declaredTotalUsd = 0m;
            string? cardReference = null;
            var inConsumptionSection = false;
            DateTime? currentDate = null;

            foreach (var row in rows)
            {
                row.TryGetValue("A", out var colA);
                row.TryGetValue("B", out var description);
                if (!string.IsNullOrWhiteSpace(colA)
                    && (colA.StartsWith("Tarjeta de ", StringComparison.OrdinalIgnoreCase)
                        || colA.TrimStart().StartsWith("Adicional de ", StringComparison.OrdinalIgnoreCase)))
                {
                    inConsumptionSection = true;
                    cardReference ??= colA.Trim();
                    currentDate = null;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(colA)
                    && colA.StartsWith("Subtotal de ", StringComparison.OrdinalIgnoreCase))
                {
                    row.TryGetValue("E", out var subtotalArs);
                    row.TryGetValue("F", out var subtotalUsd);
                    if (TryParseAmount(subtotalArs, out var ars)) declaredTotalArs += ars;
                    if (TryParseAmount(subtotalUsd, out var usd)) declaredTotalUsd += usd;
                    inConsumptionSection = false;
                    currentDate = null;
                    continue;
                }
                if (!inConsumptionSection || string.IsNullOrWhiteSpace(description)
                    || description.Equals("Descripción", StringComparison.OrdinalIgnoreCase))
                    continue;

                currentDate = ParseDate(colA) ?? currentDate;
                if (!currentDate.HasValue) continue;

                row.TryGetValue("E", out var arsText);
                row.TryGetValue("F", out var usdText);
                var currency = !string.IsNullOrWhiteSpace(usdText) ? "USD" : "ARS";
                var amountText = currency == "USD" ? usdText : arsText;
                if (!TryParseAmount(amountText, out var amount) || amount <= 0) continue;

                row.TryGetValue("C", out var installmentText);
                row.TryGetValue("D", out var voucher);
                var installment = InstallmentRegex().Match(installmentText ?? string.Empty);
                int? actual = installment.Success ? int.Parse(installment.Groups[1].Value) : null;
                int? total = installment.Success ? int.Parse(installment.Groups[2].Value) : null;
                var isPending = description.EndsWith("- Pendiente", StringComparison.OrdinalIgnoreCase);
                var cleanDescription = PendingSuffixRegex().Replace(description.Trim(), string.Empty).Trim();
                items.Add(new BankItem(currentDate.Value, cleanDescription, amount, currency,
                    actual, total, string.IsNullOrWhiteSpace(voucher) || voucher == "-" ? null : voucher, isPending));
            }

            if (declaredTotalArs <= 0)
                declaredTotalArs = items.Where(x => x.Currency == "ARS").Sum(x => x.Amount);
            if (declaredTotalUsd <= 0)
                declaredTotalUsd = items.Where(x => x.Currency == "USD").Sum(x => x.Amount);
            return new ParsedStatement(items, cardReference, closingDate, dueDate,
                declaredTotalArs, declaredTotalUsd);
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException("El archivo no tiene el formato esperado de consumos de tarjeta.", ex);
        }
    }

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return [];
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return document.Descendants(ns + "si")
            .Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value)))
            .ToList();
    }

    private static string ReadCell(XElement cell, IReadOnlyList<string> sharedStrings, XNamespace ns)
    {
        var value = cell.Element(ns + "v")?.Value ?? string.Empty;
        return (string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index)
            && index >= 0 && index < sharedStrings.Count ? sharedStrings[index] : value;
    }

    private static string ColumnName(string reference) => new(reference.TakeWhile(char.IsLetter).ToArray());

    private static bool TryParseAmount(string? value, out decimal amount)
    {
        var clean = (value ?? string.Empty).Replace("U$S", string.Empty).Replace("$", string.Empty)
            .Replace(".", string.Empty).Replace(",", ".").Trim();
        return decimal.TryParse(clean, NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out amount);
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphaNumericRegex();

    [GeneratedRegex(@"^(\d+)\s+de\s+(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex InstallmentRegex();

    [GeneratedRegex(@"\s*-\s*Pendiente$", RegexOptions.IgnoreCase)]
    private static partial Regex PendingSuffixRegex();
}
