using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

public static class InterestExpenseHelper
{
    public static async Task<HashSet<string>> SettledPeriodsAsync(IApplicationDbContext context,int user,CancellationToken ct)
    {
        var recorded=await context.AccountInterestMonthlyCharge.AsNoTracking()
            .Where(c=>c.UserID==user && c.TransactionID.HasValue)
            .Join(context.Transaction.AsNoTracking(),c=>c.TransactionID,t=>(int?)t.ID,
                (c,t)=>new {c.AccountID,c.Year,c.Month,c.TotalInterest,Paid=t.Amount,t.Description,PaymentAccount=t.AccountID})
            .ToListAsync(ct);
        return recorded.Where(c=>c.AccountID==c.PaymentAccount && IsBundledLiquidation(c.Paid,c.TotalInterest,c.Description))
            .Select(c=>$"{c.AccountID}:{new DateTime(c.Year,c.Month,1).AddMonths(1):yyyy-MM}").ToHashSet();
    }
    public static bool IsBundledLiquidation(decimal paid,decimal interest,string? description)
        => paid>0 && ((interest>0 && paid>interest+.01m)
            || ((description??"").Contains("iva",StringComparison.OrdinalIgnoreCase)
                && (description??"").Contains("sellos",StringComparison.OrdinalIgnoreCase)));
    public static bool IsSettledPeriod(FixedExpense expense,ISet<string> settled)
        => IsAutomaticOverdraftCharge(expense) && settled.Contains($"{expense.AccountID}:{expense.PaymentYearMonth}");

    public static bool IsAutomaticInterest(FixedExpense expense)
    {
        var name = expense.Name ?? string.Empty;
        return name.StartsWith("Intereses por descubierto", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Cobro de interés por descubierto", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Cobro de interes por descubierto", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAutomaticOverdraftCharge(FixedExpense expense)
    {
        var name = expense.Name ?? string.Empty;
        return IsAutomaticInterest(expense)
            || name.StartsWith("IVA sobre intereses por descubierto", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("IVA ", StringComparison.OrdinalIgnoreCase)
               && (name.Contains("interés por descubierto", StringComparison.OrdinalIgnoreCase)
                   || name.Contains("interes por descubierto", StringComparison.OrdinalIgnoreCase))
            || name.StartsWith("Impuesto de sellos por descubierto", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLiveAccrual(FixedExpense expense, DateTime today)
    {
        if (!IsAutomaticOverdraftCharge(expense) || string.IsNullOrWhiteSpace(expense.PaymentYearMonth))
            return false;

        var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
        return expense.PaymentYearMonth == $"{nextMonth.Year}-{nextMonth.Month:D2}";
    }
}
