using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.FixedExpense.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Domain.Enums;
using System.Globalization;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class GetAllFixedExpensesHandler(
    IApplicationDbContext context,
    IDolarService dolarService,
    IAccountInterestService accountInterestService)
    : IRequestHandler<GetAllFixedExpensesQuery, List<FixedExpenseDto>>
{
    public async Task<List<FixedExpenseDto>> Handle(GetAllFixedExpensesQuery request, CancellationToken cancellationToken)
    {
        var culture = new CultureInfo("es-AR");
        await accountInterestService.RunAccrualAsync(cancellationToken);

        // El call HTTP al dólar corre en paralelo con las queries de DB.
        // EF Core DbContext no es thread-safe: las queries de DB van secuenciales.
        var dolarTask = dolarService.GetDolarBolsaAsync();

        var currentMonthKey = $"{request.Year}-{request.Month:D2}";

        var fixedExpenses = await context.FixedExpense
            .AsNoTracking()
            .Include(f => f.Loan)
            .Include(f => f.Category)
            .Include(f => f.Account)
            .Where(f => f.UserID == request.UserID
                     && (f.PaymentYearMonth == null || f.PaymentYearMonth == currentMonthKey))
            .OrderBy(f => f.PaymentDay)
            .ToListAsync(cancellationToken);

        fixedExpenses = fixedExpenses
            .Where(f => f.Active || !InterestExpenseHelper.IsAutomaticOverdraftCharge(f))
            .ToList();

        var paidViaTransaction = await context.Transaction
            .AsNoTracking()
            .Where(t => t.FixedExpenseID != null
                     && ((t.Date.Year == request.Year && t.Date.Month == request.Month
                         && !context.ProjectionScheduleOverride.Any(o => o.UserID == request.UserID && o.SourceType == "Gestionado:GastoFijo"
                             && o.SourceID == t.FixedExpenseID && o.Amount == t.ID && o.YearMonth != currentMonthKey))
                         || context.ProjectionScheduleOverride.Any(o => o.UserID == request.UserID && o.SourceType == "Gestionado:GastoFijo"
                             && o.SourceID == t.FixedExpenseID && o.Amount == t.ID && o.YearMonth == currentMonthKey)))
            .Select(t => new { ExpenseID = t.FixedExpenseID!.Value, t.Amount, Currency = "ARS" })
            .ToListAsync(cancellationToken);

        var paidViaCreditCard = await context.CreditCardTransaction
            .AsNoTracking()
            .Where(t => t.FixedExpenseID != null
                     && t.TransactionDate.Year == request.Year
                     && t.TransactionDate.Month == request.Month)
            .Select(t => new { ExpenseID = t.FixedExpenseID!.Value, t.Amount, Currency = t.Account.Currency })
            .ToListAsync(cancellationToken);

        decimal dolarRate = await dolarTask;

        var ccAccounts = await context.Account
            .AsNoTracking()
            .Where(a => a.UserID == request.UserID && a.Type == AccountType.TarjetaCredito)
            .ToListAsync(cancellationToken);
        var ccById = ccAccounts.ToDictionary(a => a.ID);

        var paidIds = paidViaTransaction.Select(t => t.ExpenseID)
            .Union(paidViaCreditCard.Select(t => t.ExpenseID))
            .ToHashSet();

        // Monto real pagado por ID (prioriza Transaction normal sobre CreditCard)
        var paidAmounts = paidViaTransaction
            .GroupBy(t => t.ExpenseID)
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(t => t.Amount), Currency: "ARS"));
        foreach (var cc in paidViaCreditCard.Where(cc => !paidAmounts.ContainsKey(cc.ExpenseID)))
            paidAmounts[cc.ExpenseID] = (cc.Amount, cc.Currency);

        var cardStatementIds=fixedExpenses.Where(f=>f.CreditCardAccountID.HasValue).Select(f=>f.ID).ToList();
        var allStatementPayments=await context.Transaction.AsNoTracking()
            .Where(t=>t.FixedExpenseID.HasValue && cardStatementIds.Contains(t.FixedExpenseID.Value))
            .GroupBy(t=>t.FixedExpenseID!.Value).Select(g=>new{ID=g.Key,Amount=g.Sum(t=>t.Amount)}).ToListAsync(cancellationToken);
        foreach(var paid in allStatementPayments)paidAmounts[paid.ID]=(paid.Amount,"ARS");

        var monthName = new DateTimeFormatInfo { MonthNames = CultureInfo.GetCultureInfo("es-AR").DateTimeFormat.MonthNames }
            .GetMonthName(request.Month);

        // Capitalizar primera letra
        if (!string.IsNullOrEmpty(monthName))
            monthName = char.ToUpper(monthName[0]) + monthName[1..];

        var monthlyOverrides = await context.ProjectionScheduleOverride.AsNoTracking()
            .Where(o => o.UserID == request.UserID && o.YearMonth == currentMonthKey).ToListAsync(cancellationToken);
        var settledInterestPeriods = await InterestExpenseHelper.SettledPeriodsAsync(context,request.UserID,cancellationToken);
        return fixedExpenses.Select(f =>
        {
            f.Amount = SistemaGastos.Application.Helpers.MonthlyProjectionHelper.Amount(monthlyOverrides, "GastoFijo", f.ID, f.Amount);
            f.PaymentDay = SistemaGastos.Application.Helpers.MonthlyProjectionHelper.Day(monthlyOverrides,
                f.CreditCardAccountID.HasValue ? "TarjetaCredito" : "GastoFijo",
                f.CreditCardAccountID ?? f.ID, f.PaymentDay, request.Year, request.Month);
            decimal amountArs = f.Currency == "USD" ? f.Amount * dolarRate : f.Amount;
            string amountFmt = f.Currency == "USD"
                ? $"USD {f.Amount:N2} (≈ {amountArs.ToString("C", culture)})"
                : f.Amount.ToString("C", culture);

            bool isPaused = !string.IsNullOrEmpty(f.PausedMonths) &&
                f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(currentMonthKey);

            bool isPaid = f.CreditCardAccountID.HasValue
                ? f.Amount <= 0
                : paidIds.Contains(f.ID) || InterestExpenseHelper.IsSettledPeriod(f,settledInterestPeriods);
            decimal? paidAmount = null;
            string? paidAmountFmt = null;

            if (isPaid && paidAmounts.TryGetValue(f.ID, out var paid))
            {
                paidAmount = paid.Amount;
                decimal paidArs = paid.Currency == "USD" ? paid.Amount * dolarRate : paid.Amount;
                paidAmountFmt = paid.Currency == "USD"
                    ? $"USD {paid.Amount:N2} (≈ {paidArs.ToString("C", culture)})"
                    : paid.Amount.ToString("C", culture);
            }

            decimal? tcMinimumAmount = null;
            decimal? tcTotalAmount = null;
            if (f.CreditCardAccountID.HasValue && ccById.ContainsKey(f.CreditCardAccountID.Value))
            {
                var ccAcc = ccById[f.CreditCardAccountID.Value];
                tcTotalAmount = amountArs;
                tcMinimumAmount = f.StatementMinimumPayment.HasValue || ccAcc.EffectiveMinimumPayment.HasValue
                    ? CreditCardProjectionHelper.GetPendingPaymentArs(ccAcc,f,TcProjectionMode.Minimo,null,dolarRate,
                        paidAmounts.TryGetValue(f.ID,out var applied)?applied.Amount:0) : null;
            }

            return new FixedExpenseDto
            {
                Loan = f.Loan == null ? null : LoanProjectionHelper.Summary(f.Loan),
                LoanInstallmentNumber = LoanProjectionHelper.InstallmentForMonth(f, request.Year, request.Month),
                ID = f.ID,
                Name = f.Name ?? string.Empty,
                Amount = f.Amount,
                AmountFormatted = amountFmt,
                Currency = f.Currency,
                PaymentDay = f.PaymentDay,
                CategoryID = f.CategoryID,
                CategoryName = f.Category?.Name ?? "Sin categoría",
                AccountID = f.AccountID,
                AccountName = f.Account?.Name ?? "Sin cuenta",
                LogoUrl = f.LogoUrl,
                Active = f.Active,
                StartDate = f.Loan == null ? f.StartDate : LoanProjectionHelper.FirstPendingDate(f),
                LastGeneratedDate = f.LastGeneratedDate,
                AlreadyPaidThisMonth = isPaid,
                PaidMonthName = isPaid ? monthName : null,
                PaidAmount = paidAmount,
                PaidAmountFormatted = paidAmountFmt,
                IsPausedThisMonth = isPaused,
                PausedMonths = f.PausedMonths,
                CreditCardAccountID = f.CreditCardAccountID,
                PaymentYearMonth = f.PaymentYearMonth,
                TcMinimumAmount = tcMinimumAmount,
                TcTotalAmount = tcTotalAmount,
                IsSystemGenerated = InterestExpenseHelper.IsLiveAccrual(f, DateTime.Today)
            };
        }).ToList();
    }
}
