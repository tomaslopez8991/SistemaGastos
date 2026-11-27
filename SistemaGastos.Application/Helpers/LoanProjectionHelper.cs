using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Helpers;

public static class LoanProjectionHelper
{
    public static async Task ValidateAsync(IApplicationDbContext db, int userId, int? accountId, int categoryId,
        LoanTermsDto terms, decimal installment, DateTime? firstDue, string currency, CancellationToken ct)
    {
        void Require(bool ok, string message) { if (!ok) throw new ValidationException(message); }
        Require(terms.OriginalPrincipal > 0 && installment > 0, "Capital y cuota deben ser mayores a cero.");
        Require(decimal.Round(terms.OriginalPrincipal, 2) == terms.OriginalPrincipal && decimal.Round(installment, 2) == installment
            && (!terms.PayoffAmount.HasValue || decimal.Round(terms.PayoffAmount.Value, 2) == terms.PayoffAmount),
            "Los importes admiten hasta dos decimales.");
        Require(terms.TotalInstallments is >= 1 and <= 600 && terms.RemainingInstallments > 0
            && terms.RemainingInstallments <= terms.TotalInstallments, "Revisá el total de cuotas y las cuotas pendientes (máximo 600).");
        Require(firstDue.HasValue && firstDue.Value.Year is >= 1900 and <= 9948, "Indicá la fecha de la primera cuota pendiente.");
        Require(terms.PaymentDay == null || terms.PaymentDay is >= 1 and <= 31, "El día mensual de vencimiento debe estar entre 1 y 31.");
        if (terms.PaymentDay.HasValue && firstDue.HasValue)
            Require(firstDue.Value.Day == Math.Min(terms.PaymentDay.Value, DateTime.DaysInMonth(firstDue.Value.Year, firstDue.Value.Month)),
                "La primera cuota debe coincidir con el día mensual de vencimiento, ajustado al último día si el mes es más corto.");
        Require(terms.PayoffAmount == null || terms.PayoffAmount > 0, "El monto de cancelación debe ser mayor a cero.");
        Require(terms.PayoffAmount.HasValue == terms.PayoffQuoteDate.HasValue, "Completá monto y fecha de la cotización de cancelación juntos.");
        Require(!terms.PayoffQuoteDate.HasValue || terms.PayoffQuoteDate.Value.Date <= DateTime.Today,
            "La cotización de cancelación no puede tener fecha futura.");
        var account = await db.Account.FirstOrDefaultAsync(a => a.ID == accountId && a.UserID == userId, ct);
        Require(account != null && account.Type != AccountType.TarjetaCredito, "Seleccioná una cuenta de pago propia que no sea tarjeta.");
        Require(account?.Currency == currency, "La moneda del préstamo debe coincidir con la cuenta de pago.");
        Require(await db.Category.AnyAsync(c => c.ID == categoryId && c.Type == "Gasto", ct), "El préstamo debe usar una categoría de gasto.");
    }

    public static void Apply(Loan loan, LoanTermsDto terms, decimal amount, string description, string currency, int accountId, int categoryId)
    {
        if (terms.PaymentDay.HasValue) loan.PaymentDay = terms.PaymentDay.Value;
        loan.OriginalPrincipal = terms.OriginalPrincipal; loan.TotalInstallments = terms.TotalInstallments;
        loan.PaidInstallments = terms.TotalInstallments - terms.RemainingInstallments;
        loan.InstallmentAmount = amount; loan.Description = description; loan.Currency = currency;
        loan.AccountID = accountId; loan.CategoryID = categoryId;
        loan.PayoffAmount = terms.PayoffAmount; loan.PayoffQuoteDate = terms.PayoffQuoteDate?.Date;
    }

    public static IEnumerable<TmpTransaction> Schedule(Loan loan, DateTime firstDue)
    {
        if (loan.PaymentDay == 0) loan.PaymentDay = firstDue.Day;
        for (var i = 0; i < loan.RemainingInstallments; i++)
        {
            var month = firstDue.AddMonths(i);
            var due = new DateTime(month.Year, month.Month, Math.Min(loan.PaymentDay, DateTime.DaysInMonth(month.Year, month.Month)));
            yield return new TmpTransaction { Loan = loan, LoanInstallmentNumber = loan.PaidInstallments + i + 1,
                UserID = loan.UserID, AccountID = loan.AccountID, CategoryID = loan.CategoryID,
                Description = loan.Description, Currency = loan.Currency, Amount = loan.InstallmentAmount,
                DateTransaction = due, EsRecurrente = false };
        }
    }

    public static DateTime? FirstPendingDate(FixedExpense expense)
    {
        if (!expense.StartDate.HasValue) return null;
        var first = expense.StartDate.Value;
        // Legacy fixed loans may retain their old start date after an actual payment.
        if (expense.Loan?.PaidInstallments > 0 && expense.LastGeneratedDate.HasValue
            && expense.LastGeneratedDate.Value >= first)
        {
            var next = new DateTime(expense.LastGeneratedDate.Value.Year, expense.LastGeneratedDate.Value.Month, 1).AddMonths(1);
            first = new DateTime(next.Year, next.Month, Math.Min(expense.PaymentDay, DateTime.DaysInMonth(next.Year, next.Month)));
        }
        return first;
    }

    public static int? InstallmentForMonth(FixedExpense expense, int year, int month)
    {
        if (expense.Loan == null || expense.Loan.RemainingInstallments <= 0 || !expense.StartDate.HasValue) return null;
        var first = FirstPendingDate(expense)!.Value;
        var offset = (year - first.Year) * 12 + month - first.Month;
        return offset >= 0 && offset < expense.Loan.RemainingInstallments ? expense.Loan.PaidInstallments + offset + 1 : null;
    }

    public static async Task ConfigureFixedExpenseAsync(IApplicationDbContext db, FixedExpense expense, LoanTermsDto? terms,
        decimal amount, string name, string currency, int accountId, int categoryId, DateTime? firstDue,
        int paymentDay, int? distributionEndDay, int? personId, CancellationToken ct)
    {
        if (expense.LoanID == null && terms == null) return;
        if (terms == null) throw new ValidationException("No se puede quitar la modalidad préstamo de un gasto vinculado.");
        if (distributionEndDay.HasValue || personId.HasValue || expense.CreditCardAccountID.HasValue)
            throw new ValidationException("El préstamo no admite distribución diaria, cobro a personas ni resumen de tarjeta.");
        terms.PaymentDay = paymentDay;
        await ValidateAsync(db, expense.UserID, accountId, categoryId, terms, amount, firstDue, currency, ct);
        var loan = expense.Loan ?? new Loan { UserID = expense.UserID };
        if (loan.SettledAt.HasValue) throw new ValidationException("El préstamo ya está cancelado.");
        if (expense.LoanID.HasValue && loan.PaidInstallments != terms.TotalInstallments - terms.RemainingInstallments)
            throw new ValidationException("Las cuotas pagadas no se modifican desde la edición.");
        Apply(loan, terms, amount, name, currency, accountId, categoryId);
        expense.Loan = loan;
        expense.Active = true; expense.PausedMonths = null;
    }

    public static LoanSummaryDto Summary(Loan loan) => new(loan.ID, loan.OriginalPrincipal, loan.TotalInstallments,
        loan.PaidInstallments, loan.RemainingInstallments, loan.ScheduledRemainingAmount,
        loan.PayoffAmount, loan.PayoffQuoteDate, loan.Currency);
}
