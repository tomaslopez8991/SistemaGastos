using System.Globalization;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class PersonDiscountHelper
{
    public sealed record Discount(decimal Amount, int InstallmentNumber, int RemainingInstallments, string? Details);
    public static bool TryMonth(string? value, out DateTime month) => DateTime.TryParseExact(value + "-01", "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out month);

    public static Discount ForMonth(Person person, DateTime statementMonth, bool hasPriorCollection = false)
    {
        var total = person.DiscountAmount ?? 0;
        if (total <= 0) return new(0, 0, 0, null);
        if (!person.DiscountInstallments.HasValue || !TryMonth(person.DiscountStartYearMonth, out var start))
            return new(hasPriorCollection ? 0 : total, 0, 0, "Descuento acordado");
        var count = person.DiscountInstallments.Value;
        var index = CreditCardCycleHelper.MonthDiff(start, CreditCardCycleHelper.MonthStart(statementMonth));
        if (index < 0) return new(0, 0, count, "El descuento comienza en " + start.ToString("MM/yyyy"));
        if (index >= count) return new(0, 0, 0, "Descuento finalizado");
        var regular = decimal.Floor(total * 100 / count) / 100;
        var amount = index == count - 1 ? total - regular * (count - 1) : regular;
        var concept = string.IsNullOrWhiteSpace(person.DiscountDescription) ? "Saldo que le debés a la persona" : person.DiscountDescription.Trim();
        var details = count == 1 ? concept + " · descuento único" : $"{concept} · cuota {index + 1}/{count}";
        var remaining = total - regular * index;
        details += " · pendiente desde este resumen: " + remaining.ToString("C", new CultureInfo("es-AR"));
        return new(amount, index + 1, count - index, details);
    }

    public static void ConfigureSnapshot(FixedIncome snapshot, decimal gross, Discount discount)
    {
        snapshot.PersonDiscountGrossAmount = gross;
        snapshot.PersonDiscountAmount = discount.Amount;
        snapshot.PersonDiscountDetails = discount.Details;
        snapshot.Amount = Math.Max(snapshot.ReceivedAmount, Math.Max(0, gross - discount.Amount));
    }
}
