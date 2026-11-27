using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Infraestructure.Services;

public class AccountInterestService(IApplicationDbContext context) : IAccountInterestService
{
    private const int InterestCategoryID = 8;
    private static readonly ConcurrentDictionary<int, SemaphoreSlim> AccountLocks = new();

    public async Task RunAccrualAsync(CancellationToken cancellationToken = default)
    {
        var settings = await context.AccountInterestSetting
            .Include(s => s.Account)
            .Where(s => s.Enabled)
            .ToListAsync(cancellationToken);

        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);

        foreach (var setting in settings)
        {
            var accountLock = AccountLocks.GetOrAdd(setting.AccountID, _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync(cancellationToken);
            try
            {
                // El mes actual se reconstruye para incorporar movimientos cargados,
                // editados o eliminados con una fecha anterior a hoy.
                var currentLogs = await context.AccountInterestDailyLog
                    .Where(l => l.AccountID == setting.AccountID && l.Date >= currentMonthStart)
                    .ToListAsync(cancellationToken);
                if (currentLogs.Count > 0)
                {
                    context.AccountInterestDailyLog.RemoveRange(currentLogs);
                    await context.SaveChangesAsync(cancellationToken);
                }

                var fromDate = setting.CreatedAt.Date > currentMonthStart
                    ? setting.CreatedAt.Date
                    : currentMonthStart;
                if (fromDate <= yesterday)
                {
                    await BuildAndSaveLogsAsync(setting, fromDate, yesterday, null, 0, 0m, cancellationToken);
                }

                // Al cambiar de mes, el último día del anterior aún no existía en el log.
                // Completar ese período antes de liquidarlo, sin sumar el devengado del mes actual.
                var previousMonth = currentMonthStart.AddMonths(-1);
                var previousStart = setting.CreatedAt.Date > previousMonth ? setting.CreatedAt.Date : previousMonth;
                var previousEnd = currentMonthStart.AddDays(-1);
                if (previousStart <= previousEnd)
                {
                    var previousLogs = await context.AccountInterestDailyLog
                        .Where(l => l.AccountID == setting.AccountID && l.Date >= previousStart && l.Date <= previousEnd)
                        .ToListAsync(cancellationToken);
                    if (previousLogs.Select(l => l.Date.Date).Distinct().Count() != (previousEnd - previousStart).Days + 1)
                    {
                        context.AccountInterestDailyLog.RemoveRange(previousLogs);
                        await context.SaveChangesAsync(cancellationToken);
                        await BuildAndSaveLogsAsync(setting, previousStart, previousEnd, null, 0, 0m, cancellationToken);
                    }
                }
                await CreateMonthlyChargesIfDueAsync(setting, cancellationToken);
                await SyncCurrentMonthExpenseAsync(setting, cancellationToken);
            }
            finally
            {
                accountLock.Release();
            }
        }
    }

    public async Task RecalculateAsync(int userId, CancellationToken cancellationToken = default)
    {
        var settings = await context.AccountInterestSetting
            .Include(s => s.Account)
            .Where(s => s.Enabled && s.UserID == userId)
            .ToListAsync(cancellationToken);

        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);
        foreach (var setting in settings)
        {
            var accountLock = AccountLocks.GetOrAdd(setting.AccountID, _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync(cancellationToken);
            try
            {
                var fromDate = setting.CreatedAt.Date > currentMonthStart
                    ? setting.CreatedAt.Date
                    : currentMonthStart;
                var logsToRemove = await context.AccountInterestDailyLog
                    .Where(l => l.AccountID == setting.AccountID && l.Date >= currentMonthStart)
                    .ToListAsync(cancellationToken);

                context.AccountInterestDailyLog.RemoveRange(logsToRemove);
                await context.SaveChangesAsync(cancellationToken);

                if (fromDate <= yesterday)
                {
                    await BuildAndSaveLogsAsync(setting, fromDate, yesterday, null, 0, 0m, cancellationToken);
                }
            }
            finally
            {
                accountLock.Release();
            }
        }
    }

    public async Task<decimal> GetTotalAccruedInterestAsync(int userId, CancellationToken cancellationToken = default)
    {
        var settings = await context.AccountInterestSetting
            .Include(s => s.Account)
            .Where(s => s.Enabled && s.UserID == userId)
            .ToListAsync(cancellationToken);
        var accountIds = settings.Select(s => s.AccountID).ToList();

        if (accountIds.Count == 0) return 0m;

        var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var monthEnd = monthStart.AddMonths(1);
        var logs = await context.AccountInterestDailyLog
            .Where(l => accountIds.Contains(l.AccountID) && l.Date >= monthStart && l.Date < monthEnd
                && l.Date < DateTime.Today)
            .ToListAsync(cancellationToken);
        var byAccount = settings.ToDictionary(s => s.AccountID);
        return logs.Sum(l => byAccount[l.AccountID].LimitRecordedDailyInterest(l.Balance, l.DailyInterest, byAccount[l.AccountID].Account.Currency));
    }

    /// <summary>
    /// Reconstruye el saldo diario de la cuenta entre fromDate y toDate (inclusive)
    /// partiendo del saldo actual y revirtiendo los movimientos posteriores a cada día.
    /// </summary>
    private async Task BuildAndSaveLogsAsync(
        AccountInterestSetting setting,
        DateTime fromDate,
        DateTime toDate,
        decimal? previousBalance,
        int previousDayCounter,
        decimal previousCumulativeInterest,
        CancellationToken cancellationToken)
    {
        var account = await context.Account
            .FirstOrDefaultAsync(a => a.ID == setting.AccountID, cancellationToken);

        if (account == null) return;

        var movements = await context.Transaction
            .Where(t => t.AccountID == setting.AccountID && t.Date.Date >= fromDate)
            .Select(t => new { t.Date, t.Amount, CategoryType = t.Category!.Type })
            .ToListAsync(cancellationToken);

        var deltasByDay = movements
            .GroupBy(m => m.Date.Date)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(m => m.CategoryType == "Ingreso" ? m.Amount : -m.Amount));

        // Saldo al cierre de cada día, reconstruido hacia atrás desde el saldo actual.
        var movementsAfterToDate = movements
            .Where(m => m.Date.Date > toDate.Date)
            .Sum(m => m.CategoryType == "Ingreso" ? m.Amount : -m.Amount);
        var endBalance = account.Balance - movementsAfterToDate;

        var balances = new Dictionary<DateTime, decimal> { [toDate] = endBalance };
        for (var d = toDate; d > fromDate; d = d.AddDays(-1))
        {
            deltasByDay.TryGetValue(d, out var delta);
            balances[d.AddDays(-1)] = balances[d] - delta;
        }

        var newLogs = new List<AccountInterestDailyLog>();
        var prevBalance = previousBalance;
        var dayCounter = previousDayCounter;
        var cumulativeInterest = previousCumulativeInterest;

        for (var d = fromDate; d <= toDate; d = d.AddDays(1))
        {
            if (d.Day == 1)
            {
                dayCounter = 0;
                cumulativeInterest = 0m;
                prevBalance = null;
            }

            var balance = Math.Round(balances[d], 2);

            dayCounter = (prevBalance.HasValue && balance == prevBalance.Value) ? dayCounter + 1 : 1;
            prevBalance = balance;

            // Interés de un día sobre el saldo al cierre. DayCounter es informativo;
            // multiplicarlo aquí y volver a acumular produciría interés triangular.
            var dailyInterest = setting.CalculateDailyInterest(balance, account.Currency);

            cumulativeInterest += dailyInterest;

            newLogs.Add(new AccountInterestDailyLog
            {
                AccountID = setting.AccountID,
                UserID = setting.UserID,
                Date = d,
                Balance = balance,
                DayCounter = dayCounter,
                DailyInterest = dailyInterest,
                CumulativeInterest = cumulativeInterest,
                CreatedAt = DateTime.UtcNow
            });
        }

        await context.AccountInterestDailyLog.AddRangeAsync(newLogs, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task CreateMonthlyChargesIfDueAsync(AccountInterestSetting setting, CancellationToken cancellationToken)
    {
        var today = DateTime.Today;

        var monthCursor = new DateTime(setting.CreatedAt.Year, setting.CreatedAt.Month, 1);
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);

        while (monthCursor < currentMonthStart)
        {
            var year = monthCursor.Year;
            var month = monthCursor.Month;

            var monthlyCharge = await context.AccountInterestMonthlyCharge
                .FirstOrDefaultAsync(c => c.AccountID == setting.AccountID && c.Year == year && c.Month == month, cancellationToken);

            // A recorded monthly liquidation is authoritative, including its taxes. Do not recreate siblings using recalculated historical rates.
            if(monthlyCharge?.TransactionID is int settledId) {
                var recorded=await context.Transaction.AsNoTracking().FirstOrDefaultAsync(t=>t.ID==settledId
                    && t.AccountID==setting.AccountID,cancellationToken);
                if(recorded!=null && InterestExpenseHelper.IsBundledLiquidation(recorded.Amount,monthlyCharge.TotalInterest,recorded.Description)) {
                    monthCursor=monthCursor.AddMonths(1);
                    continue;
                }
            }

            var monthLogs = await context.AccountInterestDailyLog
                .Where(l => l.AccountID == setting.AccountID && l.Date.Year == year && l.Date.Month == month)
                .Select(l => new { l.DailyInterest, l.Balance })
                .ToListAsync(cancellationToken);
            var totalInterest = monthLogs.Count > 0 ? monthLogs.Sum(l => setting.LimitRecordedDailyInterest(l.Balance, l.DailyInterest, setting.Account.Currency)) : monthlyCharge?.TotalInterest ?? 0m;
            var stampTax = setting.ApplyStampTax
                ? Math.Round(monthLogs.Sum(l => setting.GetChargeableOverdraft(l.Balance, setting.Account.Currency))
                    * setting.StampTaxAnnualRate / 365m, 2)
                : 0m;
            var vat = setting.ApplyVat
                ? Math.Round(totalInterest * setting.VatRate, 2)
                : 0m;

            totalInterest = Math.Round(totalInterest, 2);

            if (totalInterest > 0)
            {
                var account = await context.Account
                    .FirstOrDefaultAsync(a => a.ID == setting.AccountID, cancellationToken);

                var categoryExists = await context.Category
                    .AnyAsync(c => c.ID == InterestCategoryID, cancellationToken);

                if (account != null && categoryExists)
                {
                    var chargeMonth = monthCursor.AddMonths(1);
                    var chargeMonthKey = $"{chargeMonth.Year}-{chargeMonth.Month:D2}";
                    var periodEnd = monthCursor.AddMonths(1).AddDays(-1);
                    var periodLabel = $"del {monthCursor:dd/MM/yy} al {periodEnd:dd/MM/yy}";
                    var expenseName = $"Cobro de interés por descubierto {periodLabel} - {account.Name}";
                    var periodExpenses = await context.FixedExpense
                        .Where(f => f.UserID == setting.UserID
                                 && f.AccountID == account.ID
                                 && f.CategoryID == InterestCategoryID
                                 && f.PaymentYearMonth == chargeMonthKey)
                        .ToListAsync(cancellationToken);
                    var fixedExpense = periodExpenses.FirstOrDefault(InterestExpenseHelper.IsAutomaticInterest);

                    if (fixedExpense == null)
                    {
                        fixedExpense = new FixedExpense
                        {
                            UserID = setting.UserID,
                            AccountID = account.ID,
                            CategoryID = InterestCategoryID,
                            Name = expenseName,
                            Amount = totalInterest,
                            Currency = account.Currency,
                            PaymentDay = 7,
                            Active = true,
                            StartDate = chargeMonth,
                            PaymentYearMonth = chargeMonthKey
                        };
                        await context.FixedExpense.AddAsync(fixedExpense, cancellationToken);
                        await context.SaveChangesAsync(cancellationToken);
                    }
                    else
                    {
                        fixedExpense.Active = true;
                        fixedExpense.Name = expenseName;
                        if (monthCursor == currentMonthStart.AddMonths(-1) && !fixedExpense.LastGeneratedDate.HasValue
                            && !await context.Transaction.AnyAsync(t => t.FixedExpenseID == fixedExpense.ID, cancellationToken))
                            fixedExpense.Amount = totalInterest;
                    }

                    await EnsureFinalTaxExpenseAsync(
                        setting, account, chargeMonth, chargeMonthKey,
                        "IVA ",
                        $"IVA {(setting.VatRate * 100):N2}% sobre interés por descubierto {periodLabel} - {account.Name}",
                        vat, cancellationToken);
                    await EnsureFinalTaxExpenseAsync(
                        setting, account, chargeMonth, chargeMonthKey,
                        "Impuesto de sellos por descubierto",
                        $"Impuesto de sellos por descubierto {periodLabel} - {account.Name}",
                        stampTax, cancellationToken);

                    if (monthlyCharge?.TransactionID is int transactionId)
                    {
                        var previousTransaction = await context.Transaction
                            .FirstOrDefaultAsync(t => t.ID == transactionId && t.FixedExpenseID == null, cancellationToken);
                        if (previousTransaction != null)
                            previousTransaction.FixedExpenseID = fixedExpense.ID;
                    }
                }
            }

            if (monthlyCharge != null && !monthlyCharge.TransactionID.HasValue)
                monthlyCharge.TotalInterest = totalInterest;

            if (monthlyCharge == null)
            {
                await context.AccountInterestMonthlyCharge.AddAsync(new AccountInterestMonthlyCharge
                {
                    AccountID = setting.AccountID,
                    UserID = setting.UserID,
                    Year = year,
                    Month = month,
                    TotalInterest = totalInterest,
                    TransactionID = null,
                    CreatedAt = DateTime.UtcNow
                }, cancellationToken);
            }

            await context.SaveChangesAsync(cancellationToken);

            monthCursor = monthCursor.AddMonths(1);
        }
    }

    private async Task SyncCurrentMonthExpenseAsync(AccountInterestSetting setting, CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var dueMonth = monthStart.AddMonths(1);
        var dueMonthKey = $"{dueMonth.Year}-{dueMonth.Month:D2}";
        var currentLogs = await context.AccountInterestDailyLog
            .Where(l => l.AccountID == setting.AccountID
                     && l.Date.Year == today.Year
                     && l.Date.Month == today.Month)
            .OrderBy(l => l.Date)
            .ToListAsync(cancellationToken);
        var accruedInterest = currentLogs.Sum(l => setting.LimitRecordedDailyInterest(l.Balance, l.DailyInterest, setting.Account.Currency));
        var accruedVat = setting.ApplyVat
            ? Math.Round(accruedInterest * setting.VatRate, 2)
            : 0m;
        var accruedStampTax = setting.ApplyStampTax
            ? Math.Round(currentLogs.Sum(l => setting.GetChargeableOverdraft(l.Balance, setting.Account.Currency))
                * setting.StampTaxAnnualRate / 365m, 2)
            : 0m;

        var account = await context.Account
            .FirstOrDefaultAsync(a => a.ID == setting.AccountID, cancellationToken);
        if (account == null) return;
        var periodEnd = monthStart.AddMonths(1).AddDays(-1);
        var periodLabel = $"del {monthStart:dd/MM/yy} al {periodEnd:dd/MM/yy}";
        var expenseName = $"Cobro de interés por descubierto {periodLabel} - {account.Name}";

        var candidates = await context.FixedExpense
            .Where(f => f.UserID == setting.UserID && f.AccountID == setting.AccountID)
            .ToListAsync(cancellationToken);
        var interestExpenses = candidates.Where(InterestExpenseHelper.IsAutomaticInterest).ToList();
        var currentExpense = interestExpenses
            .FirstOrDefault(f => f.PaymentYearMonth == dueMonthKey);

        if (currentExpense == null)
        {
            currentExpense = new FixedExpense
            {
                UserID = setting.UserID,
                AccountID = account.ID,
                Name = expenseName
            };
            await context.FixedExpense.AddAsync(currentExpense, cancellationToken);
        }

        currentExpense.Amount = Math.Round(accruedInterest, 2);
        currentExpense.Currency = account.Currency;
        currentExpense.CategoryID = InterestCategoryID;
        currentExpense.PaymentDay = 7;
        currentExpense.Active = true;
        currentExpense.StartDate = dueMonth;
        currentExpense.PaymentYearMonth = dueMonthKey;

        foreach (var duplicate in interestExpenses.Where(f => f.ID != currentExpense.ID && f.PaymentYearMonth == dueMonthKey))
            duplicate.Active = false;

        await SyncLiveTaxExpenseAsync(
            setting, account, candidates, dueMonth, dueMonthKey,
            "IVA ",
            $"IVA {(setting.VatRate * 100):N2}% sobre interés por descubierto {periodLabel} - {account.Name}",
            accruedVat, setting.ApplyVat, cancellationToken);
        await SyncLiveTaxExpenseAsync(
            setting, account, candidates, dueMonth, dueMonthKey,
            "Impuesto de sellos por descubierto",
            $"Impuesto de sellos por descubierto {periodLabel} - {account.Name}",
            accruedStampTax, setting.ApplyStampTax, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureFinalTaxExpenseAsync(
        AccountInterestSetting setting,
        Account account,
        DateTime chargeMonth,
        string chargeMonthKey,
        string namePrefix,
        string name,
        decimal amount,
        CancellationToken cancellationToken)
    {
        if (amount <= 0) return;

        var periodExpenses = await context.FixedExpense
            .Where(f => f.UserID == setting.UserID
                     && f.AccountID == account.ID
                     && f.CategoryID == InterestCategoryID
                     && f.PaymentYearMonth == chargeMonthKey)
            .ToListAsync(cancellationToken);
        var expense = periodExpenses.FirstOrDefault(f =>
            f.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase));
        if (expense != null)
        {
            expense.Active = true;
            expense.Name = name;
            var currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            if (chargeMonth == currentMonth && !expense.LastGeneratedDate.HasValue
                && !await context.Transaction.AnyAsync(t => t.FixedExpenseID == expense.ID, cancellationToken))
                expense.Amount = amount;
            return;
        }

        await context.FixedExpense.AddAsync(new FixedExpense
        {
            UserID = setting.UserID,
            AccountID = account.ID,
            CategoryID = InterestCategoryID,
            Name = name,
            Amount = amount,
            Currency = account.Currency,
            PaymentDay = 7,
            Active = true,
            StartDate = chargeMonth,
            PaymentYearMonth = chargeMonthKey
        }, cancellationToken);
    }

    private async Task SyncLiveTaxExpenseAsync(
        AccountInterestSetting setting,
        Account account,
        List<FixedExpense> candidates,
        DateTime dueMonth,
        string dueMonthKey,
        string namePrefix,
        string name,
        decimal amount,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var expense = candidates.FirstOrDefault(f =>
            f.PaymentYearMonth == dueMonthKey
            && f.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase));
        if (!enabled)
        {
            if (expense != null) expense.Active = false;
            return;
        }

        if (expense == null)
        {
            expense = new FixedExpense
            {
                UserID = setting.UserID,
                AccountID = account.ID,
                Name = name
            };
            await context.FixedExpense.AddAsync(expense, cancellationToken);
        }

        expense.Name = name;
        expense.Amount = amount;
        expense.Currency = account.Currency;
        expense.CategoryID = InterestCategoryID;
        expense.PaymentDay = 7;
        expense.Active = true;
        expense.StartDate = dueMonth;
        expense.PaymentYearMonth = dueMonthKey;
    }
}
