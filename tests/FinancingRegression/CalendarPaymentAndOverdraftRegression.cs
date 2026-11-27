using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Accounts.Commands;
using SistemaGastos.Application.Features.Accounts.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
using SistemaGastos.Infraestructure.Services;

internal static class CalendarPaymentAndOverdraftRegression
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
    public static async Task RunAsync()
    {
        await VerifyIndependentFullMonthsAsync();
        await VerifyOverdraftCapAsync();
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var card = new Account { MinimumPaymentManualOverride = 750m, Currency = "ARS" };
        var statement = new FixedExpense { Amount = 250m };
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Minimo, null, 1, 750) == 0,
            "Minimum already paid must not be projected a second time");
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Total, null, 1, 750) == 250,
            "Total mode retains the real unpaid remainder without deducting payment twice");
        statement.Amount = 900;
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Minimo, null, 1, 100) == 650,
            "Partial minimum projects only the missing portion");
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Personalizado, 800, 1, 100) == 700,
            "Custom monthly payment target discounts recorded payments");
        card.MinimumPaymentManualOverride = null; card.MinimumPaymentPercentage = 20;
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Minimo, null, 1, 100) == 100,
            "Percentage minimum uses reconstructed statement total, not mutable account balance");
        card.Currency = "USD"; card.MinimumPaymentManualOverride = 5;
        statement.Amount = 10;
        Require(CreditCardProjectionHelper.GetPendingPaymentArs(card, statement, TcProjectionMode.Minimo, null, 1500, 3000) == 4500,
            "USD minimum and recorded ARS payment remain in comparable units");

        await using (var schemaContext = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=NoConnectionRegression;Integrated Security=true;TrustServerCertificate=true").Options))
        {
            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(schemaContext);
            var sql = migrator.GenerateScript("20261001190252_AddBudgetCalendarDistribution", "20261013120000_AddAccountBalanceWarning");
            Require(sql.Contains("ADD [BalanceWarningThreshold]") && !sql.Contains("UPDATE [Account]")
                && !sql.Contains("DELETE FROM [Transaction]"), "Pending migration adds warning configuration without changing financial balances");
            var select = schemaContext.Account.Where(a => a.BalanceWarningThreshold != null).ToQueryString();
            Require(select.Contains("BalanceWarningThreshold"), "SQL model maps warning field without connecting to live database");
        }

        await using (var db = Db())
        {
            var bank = new Account { ID = 1, UserID = 1, Name = "Santander", Currency = "ARS", Type = AccountType.Banco, Balance = 5000 };
            card = new Account { ID = 2, UserID = 1, Name = "VISA", Currency = "ARS", Type = AccountType.TarjetaCredito,
                Balance = -1000, MinimumPaymentManualOverride = 500, TcProjectionMode = TcProjectionMode.Minimo,
                TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate, ClosingDay = 1, DueDay = 10, DueMonthOffset = 1 };
            var current = new FixedExpense { ID = 1, UserID = 1, AccountID = 1, CategoryID = 1,
                CreditCardAccountID = 2, Name = "Total TC", Amount = 1000, StatementPurchases = 1000,
                Currency = "ARS", Active = false, RolledOverDate = DateTime.Today, PaymentDay = 10,
                PaymentYearMonth = month.ToString("yyyy-MM"), StatementDueDate = month.AddDays(9) };
            var future = new FixedExpense { ID = 2, UserID = 1, AccountID = 1, CategoryID = 1, CreditCardAccountID = 2,
                Name = "Resumen futuro", Amount = 1000, StatementPurchases = 0, FinancedPrincipal = 1000,
                Currency = "ARS", Active = true, PaymentDay = 10, PaymentYearMonth = month.AddMonths(1).ToString("yyyy-MM"),
                StatementDueDate = month.AddMonths(1).AddDays(9) };
            db.AddRange(bank, card, current, future, new Category { ID = 1, Name = "Tarjeta de crédito", Type = "Gasto" });
            await db.SaveChangesAsync(default);
            var pay = new PayCreditCardHandler(db, new FixedDolar());
            var receipt = await pay.Handle(new PayCreditCardCommand(2, 1, 500, DateTime.Today, 1), default);
            Require(current.Amount == 500 && future.Amount == 1000 && db.Transaction.Single(t => t.ID == receipt.TransactionID).FixedExpenseID == 1,
                "Payment without explicit statement applies to current rolled-over cycle, never future cycle");
            var handler = new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual());
            var calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(!calendar.Days.SelectMany(d => d.Items).Any(i => i.TcAccountId == 2),
                "Calendar removes covered minimum after actual payment");
            var monthly = await new GetProjectedBalancesHandler(db, new FixedDolar())
                .Handle(new GetProjectedBalancesQuery(1), default);
            Require(monthly.Single(m => m.Key == month.ToString("yyyy-MM")).PendingInstallments == 0,
                "Monthly summary also removes already-covered minimum after actual payment");
            card.TcProjectionMode = TcProjectionMode.Total;
            await db.SaveChangesAsync(default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(calendar.Days.SelectMany(d => d.Items).Where(i => i.TcAccountId == 2).Sum(i => i.Amount) == 500,
                "Calendar total mode shows remaining 500 after minimum, not original 1000");
            await pay.Handle(new PayCreditCardCommand(2, 1, 500, DateTime.Today, 1, 1), default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(!calendar.Days.SelectMany(d => d.Items).Any(i => i.TcAccountId == 2), "Fully paid statement disappears from current calendar");
            var next = month.AddMonths(1);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, next.Year, next.Month, 1), default);
            Require(calendar.Days.SelectMany(d => d.Items).Where(i => i.TcAccountId == 2)
                    .All(i => i.TcFinancedPrincipal == 0 && i.TcTotalAmount < 100),
                "Paid rolled statement cannot reappear as capital; only elapsed financing may remain");
            Require(bank.Balance == 4000 && current.Amount == 0, "Reading calendar does not debit recorded card payments again");
        }

        await using (var db = Db())
        {
            var bank = new Account { ID = 1, UserID = 1, Name = "Santander", Currency = "ARS", Type = AccountType.Banco,
                Balance = -1000, BalanceWarningThreshold = -1000 };
            var other = new Account { ID = 2, UserID = 1, Name = "Otra", Currency = "ARS", Type = AccountType.Banco, Balance = 1000000 };
            db.AddRange(bank, other, new Category { ID = 8, Name = "Cargos", Type = "Gasto" },
                new AccountInterestSetting { ID = 1, AccountID = 1, UserID = 1, InterestRate = .365m,
                    CreatedAt = month.AddMonths(-1), ApplyVat = true, VatRate = .21m, ApplyStampTax = true, StampTaxAnnualRate = .012m });
            for (var d = month; d < DateTime.Today; d = d.AddDays(1))
                db.Add(new AccountInterestDailyLog { AccountID = 1, UserID = 1, Date = d, Balance = -1000,
                    DailyInterest = 1, CumulativeInterest = 99999 });
            db.Add(new AccountInterestDailyLog { AccountID = 1, UserID = 1, Date = month.AddDays(-2), Balance = -1000,
                DailyInterest = 9999, CumulativeInterest = 99999 });
            db.Add(new FixedExpense { ID = 1, UserID = 1, AccountID = 1, CategoryID = 8, Active = true,
                Name = "Cobro de interés por descubierto parcial", Currency = "ARS", Amount = 1,
                PaymentDay = 7, PaymentYearMonth = month.AddMonths(1).ToString("yyyy-MM"), StartDate = month.AddMonths(1) });
            await db.SaveChangesAsync(default);
            var handler = new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual());
            var calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(calendar.Days.First().AccountBalances.First(a => a.AccountId == 1).AccruedInterest == 1,
                "Current month starts day one with only that day's interest, ignoring legacy cumulative field");
            var last = calendar.Days.Last().AccountBalances.First(a => a.AccountId == 1);
            Require(last.AccruedInterest == DateTime.DaysInMonth(month.Year, month.Month) && last.InterestIsEstimated,
                "Current month projects overdraft through its last day using each daily balance");
            Require(calendar.Days.All(d => d.HasBalanceWarning), "Threshold equality warns on every day of selected account");
            var next = month.AddMonths(1);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, next.Year, next.Month, 1), default);
            Require(calendar.Days.First().AccountBalances.First(a => a.AccountId == 1).AccruedInterest == 1,
                "Next month resets accrual rather than adding previous month interest");
            var charges = calendar.Days.SelectMany(d => d.Items).Where(i => i.SourceType == "InteresEstimado").Sum(i => i.Amount);
            Require(charges == last.AccruedInterest + last.Vat + last.StampTax,
                "Next month charges full prior-month projection once, replacing partial live accrual row");
            var following = next.AddMonths(1);
            var after = await handler.Handle(new GetDailyBalancesQuery(1, following.Year, following.Month, 1), default);
            var firstAfter = after.Days.First().AccountBalances.First(a => a.AccountId == 1);
            Require(firstAfter.AccruedInterest == Math.Round(Math.Abs(firstAfter.Balance) * .365m / 365m, 2),
                "Following month uses only its first daily balance even while bank debt carries forward");
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, next.Year, next.Month, 2), default);
            Require(calendar.Days.All(d => !d.HasBalanceWarning), "Selecting another account does not inherit Santander warning");
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, next.Year, next.Month, 0), default);
            Require(calendar.Days.First().Balance > 0 && calendar.Days.First().HasBalanceWarning,
                "Consolidated positive balance cannot hide an individual account threshold breach");
            bank.Balance = -999;
            await db.SaveChangesAsync(default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(calendar.Days.All(d => !d.HasBalanceWarning), "Balance above threshold does not warn");
            bank.Balance = -1001;
            await db.SaveChangesAsync(default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(calendar.Days.All(d => d.HasBalanceWarning), "Balance below threshold warns");
            bank.Balance = -1000;
            db.Add(new Account { ID = 3, UserID = 1, Name = "USD", Currency = "USD", Type = AccountType.Banco,
                Balance = -10, BalanceWarningThreshold = -9 });
            await db.SaveChangesAsync(default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 3), default);
            Require(calendar.Days.All(d => d.HasBalanceWarning) && calendar.Days.First().AccountBalances
                .Single(a => a.AccountId == 3).BalanceWarningThreshold == -13500,
                "Foreign currency threshold converts with the same rate as daily balance");
            bank.BalanceWarningThreshold = null;
            await db.SaveChangesAsync(default);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
            Require(calendar.Days.All(d => !d.HasBalanceWarning), "Clearing threshold disables account alerts");
            var user = new Login { ID = 1, Username = "regression", Email = "test@example.invalid", Password = "test" };
            db.Add(user); bank.Login = user;
            await db.SaveChangesAsync(default);
            var mapper = new AutoMapper.MapperConfiguration(cfg => cfg.AddProfile<SistemaGastos.Application.Mappings.MappingProfile>()).CreateMapper();
            var update = new UpdateAccountHandler(db, mapper, new CurrentUser());
            var dto = new SistemaGastos.Application.DTOs.UpdateAccountDto(1, bank.Name, "ARS", -1000,
                null, null, AccountType.Banco, null, null, null, null, null, null, BalanceWarningThreshold: -1200);
            Require(await update.Handle(new UpdateAccountCommand(dto), default) && bank.BalanceWarningThreshold == -1200,
                "Account edit persists warning configuration through DTO mapping");
            var read = await new GetAccountsHandlers(db, mapper, new CurrentUser())
                .Handle(new SistemaGastos.Application.Features.Accounts.Queries.GetAccountByIdQuery(1), default);
            Require(read?.BalanceWarningThreshold == -1200, "Account edit form reloads its stored threshold");
            await update.Handle(new UpdateAccountCommand(dto with { BalanceWarningThreshold = null }), default);
            Require(bank.BalanceWarningThreshold == null, "Account edit persists empty threshold as disabled");
            var previous = month.AddMonths(-1);
            calendar = await handler.Handle(new GetDailyBalancesQuery(1, previous.Year, previous.Month, 1), default);
            Require(calendar.Days.Count == DateTime.DaysInMonth(previous.Year, previous.Month)
                && calendar.Days.First().AccountBalances.First(a => a.AccountId == 1).AccruedInterest == 1,
                "Historical calendar reconstructs daily balances and accrues only within selected month");
            Require(calendar.MonthlyInterest.Single().Interest == calendar.Days.Sum(d => d.AccountBalances.Single(a => a.AccountId == 1).DailyInterest)
                && !calendar.MonthlyInterest.Single().IsEstimated,
                "Historical full-month summary sums only selected month's daily interest");
            var interestPage = await new SistemaGastos.Application.Features.AccountInterest.Handlers.GetAccountInterestPageHandler(db)
                .Handle(new SistemaGastos.Application.Features.AccountInterest.Queries.GetAccountInterestPageQuery(1), default);
            Require(interestPage.Settings.Single().CumulativeInterest == (DateTime.Today - month).Days,
                "Interest page sums only current month's daily interest, never saved legacy cumulative values");
            Require(interestPage.RecentLogs.Where(l => l.Date >= month).All(l => l.CumulativeInterest == l.Date.Day),
                "Interest daily detail resets cumulative totals independently for each calendar month");
            var service = new AccountInterestService(db);
            Require(await service.GetTotalAccruedInterestAsync(1) == (DateTime.Today - month).Days,
                "Current total ignores prior-month logs and stale cumulative fields");
            db.AddRange(new FixedExpense { ID = 2, UserID = 1, AccountID = 1, CategoryID = 8, Active = true,
                Name = "Cobro de interés por descubierto parcial anterior", Currency = "ARS", Amount = 5,
                PaymentDay = 7, PaymentYearMonth = month.ToString("yyyy-MM"), StartDate = month },
                new FixedExpense { ID = 3, UserID = 1, AccountID = 1, CategoryID = 8, Active = true,
                Name = "IVA sobre interés por descubierto anterior", Currency = "ARS", Amount = 1,
                PaymentDay = 7, PaymentYearMonth = month.ToString("yyyy-MM"), StartDate = month });
            await db.SaveChangesAsync(default);
            await service.RunAccrualAsync();
            var previousLogs = await db.AccountInterestDailyLog.Where(l => l.AccountID == 1 && l.Date >= previous && l.Date < month).ToListAsync();
            Require(previousLogs.Count == DateTime.DaysInMonth(previous.Year, previous.Month)
                && previousLogs.Last(l => l.Date == month.AddDays(-1)).DailyInterest == 1,
                "Accrual service completes previous month's last day before monthly charge");
            Require(db.FixedExpense.Single(f => f.ID == 2).Amount == previousLogs.Count
                && db.FixedExpense.Single(f => f.ID == 3).Amount == Math.Round(previousLogs.Count * .21m, 2),
                "Monthly closure replaces partial unpaid interest and VAT with complete prior-month amounts");
            var paid = db.FixedExpense.Single(f => f.ID == 2);
            paid.Amount = 17m; paid.LastGeneratedDate = DateTime.Today;
            await db.SaveChangesAsync(default);
            await service.RunAccrualAsync();
            Require(paid.Amount == 17m, "Monthly recalculation preserves previously paid financial charges");
        }
    }
    private static async Task VerifyIndependentFullMonthsAsync()
    {
        await using var db = Db();
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var next = month.AddMonths(1);
        db.AddRange(new Account { ID = 1, UserID = 1, Name = "Banco", Currency = "ARS",
                Type = AccountType.Banco, Balance = -1000 },
            new Category { ID = 1, Name = "Ingreso", Type = "Ingreso" },
            new Category { ID = 2, Name = "Gasto", Type = "Gasto" },
            new AccountInterestSetting { ID = 1, AccountID = 1, UserID = 1, InterestRate = .365m,
                CreatedAt = month.AddMonths(-1), ApplyVat = true, VatRate = .21m,
                ApplyStampTax = true, StampTaxAnnualRate = .012m },
            new TmpTransaction { ID = 1, UserID = 1, AccountID = 1, CategoryID = 1,
                Description = "Ingreso noviembre", Amount = 100000, DateTransaction = next.AddDays(9) },
            new TmpTransaction { ID = 2, UserID = 1, AccountID = 1, CategoryID = 2,
                Description = "Gasto noviembre", Amount = 200000, DateTransaction = next.AddDays(19) });
        await db.SaveChangesAsync(default);
        var handler = new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual());
        var first = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
        var second = await handler.Handle(new GetDailyBalancesQuery(1, next.Year, next.Month, 1), default);
        foreach (var calendar in new[] { first, second })
        {
            var summary = calendar.MonthlyInterest.Single();
            var expected = calendar.Days.Sum(d => Math.Round(Math.Max(0, -d.AccountBalances.Single().Balance) * .365m / 365m, 2));
            Require(summary.Interest == expected && summary.Interest == calendar.Days.Sum(d => d.AccountBalances.Single().DailyInterest),
                $"Full {calendar.MonthLabel} total sums only its own daily closing balances");
            Require(summary.PeriodStart == calendar.Days.First().Date && summary.PeriodEnd == calendar.Days.Last().Date,
                $"Full {calendar.MonthLabel} period includes day one through last day");
            Require(summary.Vat == Math.Round(expected * .21m, 2)
                && summary.StampTax == Math.Round(calendar.Days.Sum(d => Math.Max(0, -d.AccountBalances.Single().Balance)) * .012m / 365m, 2),
                $"Full {calendar.MonthLabel} taxes use only this month's interest and balances");
        }
        Require(second.Days.Skip(9).Take(10).All(d => d.AccountBalances.Single().DailyInterest == 0)
            && second.Days.Last().AccountBalances.Single().DailyInterest > 1,
            "Monthly sum handles positive days with zero interest and changing negative daily balances");
        Require(second.Days.First().AccountBalances.Single().AccruedInterest == second.Days.First().AccountBalances.Single().DailyInterest,
            "Next month's running interest starts from zero independently of previous full-month total");
        var charges = second.Days.SelectMany(d => d.Items).Where(i => i.SourceType == "InteresEstimado").ToList();
        Require(charges.Sum(i => i.Amount) == first.MonthlyInterest.Single().Total
            && charges.All(i => i.Description.Contains(month.ToString("MMMM yyyy", new System.Globalization.CultureInfo("es-AR")))),
            "Next-month payment explicitly identifies the prior accrual month");
        var again = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month, 1), default);
        Require(again.MonthlyInterest.Single().Total == first.MonthlyInterest.Single().Total,
            "Navigating back leaves each full-month sum independent and unchanged");
    }
    private static async Task VerifyOverdraftCapAsync()
    {
        var setting = new AccountInterestSetting { InterestRate = 1.55m, ApplyVat = true,
            VatRate = .21m, ApplyStampTax = true, StampTaxAnnualRate = .012m };
        Require(setting.CalculateDailyInterest(0) == 0 && setting.CalculateDailyInterest(10000000) == 0,
            "Zero and positive daily balances generate no overdraft interest");
        Require(setting.CalculateDailyInterest(-2000000) == 8493.15m
            && setting.CalculateDailyInterest(-20000000) == 8493.15m
            && setting.CalculateDailyInterest(-1000000) == 4246.58m,
            "Daily interest caps principal at ARS 2 million and keeps smaller negative balances proportional");
        await using var db = Db();
        var current = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var december = new DateTime(current.Year, 12, 1);
        if (december <= current) december = december.AddYears(1);
        var january = december.AddMonths(1);
        var bank = new Account { ID = 1, UserID = 1, Name = "Banco", Currency = "ARS", Type = AccountType.Banco, Balance = -20000000 };
        setting.ID = 1; setting.AccountID = 1; setting.UserID = 1; setting.CreatedAt = current;
        db.AddRange(bank, setting, new Category { ID = 8, Name = "Intereses", Type = "Gasto" },
            new Category { ID = 1, Name = "Ingreso", Type = "Ingreso" },
            new Category { ID = 2, Name = "Gasto", Type = "Gasto" },
            new TmpTransaction { ID = 1, UserID = 1, AccountID = 1, CategoryID = 1,
                Description = "Saldo positivo", Amount = 50000000, DateTransaction = january.AddDays(9) },
            new TmpTransaction { ID = 2, UserID = 1, AccountID = 1, CategoryID = 2,
                Description = "Nuevo descubierto", Amount = 100000000, DateTransaction = january.AddDays(19) });
        await db.SaveChangesAsync(default);
        var handler = new GetDailyBalancesHandler(db, new FixedDolar(), new NoAccrual());
        var dec = await handler.Handle(new GetDailyBalancesQuery(1, december.Year, december.Month, 1), default);
        Require(dec.MonthlyInterest.Single().Interest == 263287.65m
            && dec.MonthlyInterest.Single().Vat == 55290.41m
            && dec.MonthlyInterest.Single().StampTax == 2038.36m,
            "December caps each of 31 days: interest 263287.65, VAT 55290.41, stamps 2038.36 at 155 percent TNA");
        var jan = await handler.Handle(new GetDailyBalancesQuery(1, january.Year, january.Month, 1), default);
        Require(jan.MonthlyInterest.Single().Interest == 21 * 8493.15m
            && jan.Days.Skip(9).Take(10).All(d => d.AccountBalances.Single().DailyInterest == 0),
            "January independently counts 21 negative days capped and excludes 10 positive days");
        Require(jan.Days.SelectMany(d => d.Items).Where(i => i.SourceType == "InteresEstimado").Sum(i => i.Amount)
                == dec.MonthlyInterest.Single().Total && bank.Balance == -20000000,
            "January collects capped December total without rewriting the recorded bank balance");
        var service = new AccountInterestService(db);
        await service.RunAccrualAsync();
        var logs = await db.AccountInterestDailyLog.Where(l => l.AccountID == 1 && l.Date >= current).ToListAsync();
        Require(logs.All(l => l.DailyInterest == 8493.15m)
            && await service.GetTotalAccruedInterestAsync(1) == logs.Count * 8493.15m,
            "Persisted daily accrual and current-month total apply the same principal cap");
        var page = await new SistemaGastos.Application.Features.AccountInterest.Handlers.GetAccountInterestPageHandler(db)
            .Handle(new SistemaGastos.Application.Features.AccountInterest.Queries.GetAccountInterestPageQuery(1), default);
        Require(page.Settings.Single().CumulativeInterest == logs.Count * 8493.15m
            && page.Settings.Single().AccruedStampTax == Math.Round(logs.Count * 2000000m * .012m / 365m, 2),
            "Interest page caps interest and stamps consistently with calendar and accrual service");
    }
    private sealed class CurrentUser : ICurrentUserService
    {
        public int? UserId => 1;
        public string? Username => "regression";
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
    }
    private sealed class FixedDolar : IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync() => Task.FromResult(1500m);
        public Task<decimal> GetDolarBolsaOnDateAsync(DateTime date) => GetDolarBolsaAsync();
        public Task<decimal> GetDolarTarjetaAsync() => Task.FromResult(1500m);
    }
    private sealed class NoAccrual : IAccountInterestService
    {
        public Task RunAccrualAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RecalculateAsync(int userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int userId, CancellationToken cancellationToken = default) => Task.FromResult(0m);
    }
}
