using System.Text.Json;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class CreditCardUsdPesificationHelper
{
    public sealed record Conversion(int SourceStatementId, DateTime DueDate, decimal UsdAmount,
        decimal ExchangeRate, decimal PrincipalArs, decimal InterestArs, decimal VatArs, decimal StampArs,
        Dictionary<int, decimal>? ArchivedBalances = null);

    public static DateTime DueDate(FixedExpense statement)
    {
        if (statement.StatementDueDate.HasValue) return statement.StatementDueDate.Value.Date;
        var month = DateTime.ParseExact(statement.PaymentYearMonth + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return month.AddDays(Math.Clamp(statement.PaymentDay, 1, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
    }

    public static async Task<int> ConvertOverdueAsync(IEnumerable<Account> accounts,
        IList<FixedExpense> statements, IDolarService rates, DateTime today)
    {
        // Preparar y validar todas las cotizaciones antes de mutar registros.
        var pending = new List<(Account Usd, Account Ars, FixedExpense Source, FixedExpense Target,
            decimal UsdAmount, DateTime Due, decimal Rate)>();
        foreach (var usd in accounts.Where(a => a.Currency == "USD"))
        {
            var source = statements.Where(f => f.CreditCardAccountID == usd.ID && f.PaymentYearMonth != null && !f.RolledOverDate.HasValue
                && !f.LastGeneratedDate.HasValue && f.Amount > 0 && f.Currency == "USD")
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
            if (source == null) continue;
            var due = DueDate(source);
            var amount = source.Amount;
            if (due >= today.Date)
            {
                // Los pagos parciales cancelan primero el capital anterior.
                amount = source.StatementPurchases.HasValue
                    ? Math.Min(source.FinancedPrincipal, Math.Max(0, source.Amount - source.StatementPurchases.Value))
                    : Math.Min(source.Amount, source.FinancedPrincipal);
                var prior = statements.Where(f => f.CreditCardAccountID == usd.ID && f.PaymentYearMonth != null
                        && string.CompareOrdinal(f.PaymentYearMonth, source.PaymentYearMonth) < 0)
                    .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
                if (amount <= 0 || prior == null) continue;
                due = DueDate(prior);
            }
            if (due >= today.Date || amount <= 0) continue;
            var ars = accounts.FirstOrDefault(a => a.Currency == "ARS"
                && CreditCardAccountGroupHelper.GetKey(a) == CreditCardAccountGroupHelper.GetKey(usd))
                ?? throw new InvalidOperationException($"Falta la tarjeta ARS del grupo {usd.Name} para financiar el saldo USD.");
            var target = statements.Where(f => f.CreditCardAccountID == ars.ID && f.PaymentYearMonth != null && f.Currency == "ARS"
                && !f.RolledOverDate.HasValue && !f.LastGeneratedDate.HasValue && DueDate(f) >= due)
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
            if (target == null)
            {
                target = new FixedExpense { UserID = source.UserID, AccountID = source.AccountID,
                    CategoryID = source.CategoryID, CreditCardAccountID = ars.ID, Currency = "ARS", Active = true,
                    Name = $"Saldo pesificado USD - {ars.Name}", PaymentYearMonth = source.PaymentYearMonth,
                    PaymentDay = source.PaymentDay, StatementDueDate = source.StatementDueDate,
                    StartDate = source.StartDate, StatementPurchases = 0,
                    StatementAnnualRate = ars.CreditCardFinancingAnnualRate,
                    StatementVatRate = ars.CreditCardFinancingVatRate, StatementStampRate = ars.CreditCardStampTaxRate };
                statements.Add(target);
            }
            var rate = await rates.GetDolarBolsaOnDateAsync(due);
            if (rate <= 0) throw new InvalidOperationException("Cotización histórica inválida para pesificar el saldo USD.");
            pending.Add((usd, ars, source, target, amount, due, rate));
        }
        foreach (var (usd, ars, source, target, amount, due, rate) in pending)
        {
            var principal = Math.Round(amount * rate, 2);
            var days = Math.Max(0, (DueDate(target) - due).Days);
            var interest = Math.Round(principal * (target.StatementAnnualRate ?? ars.CreditCardFinancingAnnualRate) / 100m * days / 365m, 2);
            var vat = Math.Round(interest * (target.StatementVatRate ?? ars.CreditCardFinancingVatRate) / 100m, 2);
            var stamp = Math.Round((principal + interest + vat) * (target.StatementStampRate ?? ars.CreditCardStampTaxRate) / 100m, 2);
            var log = string.IsNullOrWhiteSpace(target.UsdPesificationDetails) ? new List<Conversion>()
                : JsonSerializer.Deserialize<List<Conversion>>(target.UsdPesificationDetails!)!;
            var archived = statements.Where(f => f.ID != source.ID && f.CreditCardAccountID == usd.ID
                && f.PaymentYearMonth != null && f.RolledOverDate.HasValue && f.Amount > 0 && DueDate(f) <= due).ToList();
            log.Add(new(source.ID, due, amount, rate, principal, interest, vat, stamp,
                archived.ToDictionary(f => f.ID, f => f.Amount)));
            foreach (var old in archived) old.Amount = 0;
            target.UsdPesificationDetails = JsonSerializer.Serialize(log);
            target.PesifiedUsdPrincipal += principal;
            target.PesifiedUsdInterest += interest;
            target.PesifiedUsdVat += vat;
            target.PesifiedUsdStampTax += stamp;
            target.FinancedPrincipal += principal;
            target.FinancingInterest += interest;
            target.FinancingVat += vat;
            target.FinancingStampTax += stamp;
            target.Amount += principal + interest + vat + stamp;
            source.Amount = Math.Max(0, source.Amount - amount);
            source.FinancedPrincipal = Math.Max(0, source.FinancedPrincipal - amount);
            // Conservar el cierre en cero para que la proyección no vuelva a generar sus consumos.
            source.Active = true;
            // Reclasificación de deuda, sin movimiento de efectivo ni pago ficticio.
            usd.Balance += amount;
            ars.Balance -= principal;
        }
        return pending.Count;
    }

    public static void AddFrozenConversion(FixedExpense projected, FixedExpense frozen)
    {
        projected.PesifiedUsdPrincipal = frozen.PesifiedUsdPrincipal;
        projected.PesifiedUsdInterest = frozen.PesifiedUsdInterest;
        projected.PesifiedUsdVat = frozen.PesifiedUsdVat;
        projected.PesifiedUsdStampTax = frozen.PesifiedUsdStampTax;
        projected.UsdPesificationDetails = frozen.UsdPesificationDetails;
        projected.FinancedPrincipal += frozen.PesifiedUsdPrincipal;
        projected.FinancingInterest += frozen.PesifiedUsdInterest;
        projected.FinancingVat += frozen.PesifiedUsdVat;
        projected.FinancingStampTax += frozen.PesifiedUsdStampTax;
        projected.Amount += frozen.PesifiedUsdPrincipal + frozen.PesifiedUsdInterest
            + frozen.PesifiedUsdVat + frozen.PesifiedUsdStampTax;
    }

    public static async Task ConvertProjectedRemaindersAsync(IEnumerable<Account> accounts,
        IDictionary<int, CreditCardProjectionHelper.StatementState> states, IDolarService rates,
        DateTime today, decimal forecastRate)
    {
        foreach (var usd in accounts.Where(a => a.Currency == "USD"))
        {
            if (!states.TryGetValue(usd.ID, out var remaining) || remaining.Statement.Amount <= 0) continue;
            var ars = accounts.FirstOrDefault(a => a.Currency == "ARS"
                && CreditCardAccountGroupHelper.GetKey(a) == CreditCardAccountGroupHelper.GetKey(usd));
            if (ars == null) throw new InvalidOperationException($"Falta la tarjeta ARS de {usd.Name} para proyectar la financiación USD.");
            var due = DueDate(remaining.Statement);
            var rate = due < today.Date ? await rates.GetDolarBolsaOnDateAsync(due) : forecastRate;
            if (rate <= 0) throw new InvalidOperationException("Cotización inválida para proyectar la pesificación USD.");
            states.TryGetValue(ars.ID, out var arsState);
            var basis = arsState?.Statement;
            var convertedPrincipal=Math.Round(remaining.Statement.Amount*rate,2);
            var copy = new FixedExpense { Amount = (basis?.Amount ?? 0) + convertedPrincipal,
                StatementAdditionalCharges=basis?.StatementAdditionalCharges,
                StatementPenaltyInterest=basis?.StatementPenaltyInterest,
                StatementMinimumDetails=basis?.StatementMinimumDetails,
                Currency = "ARS", PaymentYearMonth = basis?.PaymentYearMonth ?? remaining.Statement.PaymentYearMonth,
                PaymentDay = basis?.PaymentDay ?? remaining.Statement.PaymentDay,
                StatementDueDate = basis?.StatementDueDate ?? remaining.Statement.StatementDueDate,
                FinancingInterest = basis?.FinancingInterest ?? 0,
                StatementMinimumPayment = basis?.StatementMinimumPayment,
                StatementMinimumEstimatedPercentage = basis?.StatementMinimumEstimatedPercentage };
            states[ars.ID] = new(copy, arsState?.Payments ?? []);
            var cleared = new FixedExpense { Currency = "USD", PaymentYearMonth = remaining.Statement.PaymentYearMonth,
                PaymentDay = remaining.Statement.PaymentDay, StatementDueDate = remaining.Statement.StatementDueDate };
            states[usd.ID] = new(cleared, []);
        }
    }
}
