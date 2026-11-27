using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;

internal static class CalendarHandlerRegression
{
    public static async Task RunAsync()
    {
        await using var context = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), options => options.EnableNullChecks(false)).Options);
        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var nextMonth = month.AddMonths(1);
        var user = new Login { ID = 1, Username = "test", Password = "test", Email = "test@example.invalid" };
        var category = new Category { ID = 1, Name = "Tarjeta de crédito", Type = "Gasto" };
        var source = new Account { ID = 1, UserID = 1, Name = "Cuenta", Currency = "ARS", Type = AccountType.Banco };
        var ars = new Account { ID = 2, UserID = 1, Name = "VISA ARS", Currency = "ARS",
            Type = AccountType.TarjetaCredito, DueDay = 9, ClosingDay = 31, DueMonthOffset = 1,
            TcProjectionMode = TcProjectionMode.Total, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate };
        var usd = new Account { ID = 3, UserID = 1, Name = "VISA USD", Currency = "USD",
            Type = AccountType.TarjetaCredito, DueDay = 9, ClosingDay = 31, DueMonthOffset = 1,
            TcProjectionMode = TcProjectionMode.Total, TcDistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate };
        context.AddRange(user, category, source, ars, usd);
        var currentArs = new FixedExpense { ID = 1, UserID = 1, AccountID = 1, CategoryID = 1,
            CreditCardAccountID = 2, Amount = 6689169.60m, Currency = "ARS", Active = true,
            PaymentYearMonth = month.ToString("yyyy-MM"), PaymentDay = 9, StatementDueDate = month.AddDays(8),
            Name = "Total TC ARS", StatementPurchases = 2300000m };
        var currentUsd = new FixedExpense { ID = 2, UserID = 1, AccountID = 1, CategoryID = 1,
            CreditCardAccountID = 3, Amount = 55.50m, Currency = "ARS", Active = true,
            PaymentYearMonth = month.ToString("yyyy-MM"), PaymentDay = 9, StatementDueDate = month.AddDays(8),
            Name = "Total TC USD", StatementPurchases = 55.50m };
        // La reconciliación de este fixture ocurre antes del vencimiento USD.
        currentUsd.PaymentDay = DateTime.DaysInMonth(month.Year, month.Month);
        currentUsd.StatementDueDate = month.AddMonths(1).AddDays(-1);
        context.AddRange(currentArs, currentUsd);
        context.AddRange(
            new CreditCardTransaction { ID = 1, AccountID = 2, Account = ars, CategoryID = 1, Category = category,
                Description = "Cargo mensual ARS", Amount = 2300000m, Fixed = true, TransactionDate = month.AddMonths(-2) },
            new CreditCardTransaction { ID = 2, AccountID = 3, Account = usd, CategoryID = 1, Category = category,
                Description = "USD del módulo", Amount = 65.49m, Fixed = true, TransactionDate = month.AddMonths(-2) });
        await context.SaveChangesAsync(default);
        var dolar = new FixedDolar();
        await new SyncCreditCardFixedExpensesHandler(context, dolar)
            .Handle(new SyncCreditCardFixedExpensesCommand(1, month.Year, month.Month), default);
        var handler = new GetDailyBalancesHandler(context, dolar, new NoAccrual());
        var current = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month), default);
        var usdItems = current.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 3).ToList();
        if (usdItems.Count == 0 || usdItems.Sum(i => i.Amount) != 98235m
            || usdItems.Any(i => i.TcTotalAmount != 98235m))
            throw new Exception("Real calendar handler must reconcile USD 55.50 to 65.49 and return ARS 98235");
        Console.WriteLine("PASS Calendar handler returns reconciled USD in ARS");

        var next = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        if (!next.Days.SelectMany(d => d.Items).Any(i => i.TcComponents.Count == 2)
            || next.Days.Any(d => d.Items.Where(i => !i.IsIncome).Sum(i => i.Amount) != d.Expense))
            throw new Exception("Grouped card rows must preserve day expenses and expose both currency legs");
        Console.WriteLine("PASS Real calendar groups both currencies without changing daily expenses");
        var nextArs = next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 2).ToList();
        if (nextArs.Count == 0 || nextArs.Any(i => i.TcFinancedPrincipal != 0 || i.TcTotalAmount >= 4000000m))
            throw new Exception("Real calendar handler carried the current month's planned total into the next month");
        Console.WriteLine("PASS Calendar handler removes previous planned total across month navigation");
        if (nextArs.Any(i => i.TcStatementDetail == null || !i.TcStatementDetail.IsProjection
            || i.TcStatementDetail.CompositionDifference != 0
            || i.TcStatementDetail.Remaining != i.TcTotalAmount))
            throw new Exception("Calendar must identify projected statement detail and reconcile it to the displayed pending amount");
        Console.WriteLine("PASS Calendar detail distinguishes simulated debt and reconciles native pending amounts");

        context.Add(new FixedExpense { ID = 3, UserID = 1, AccountID = 1, CategoryID = 1,
            CreditCardAccountID = 2, Amount = 9566784.80m, Currency = "ARS", Active = true,
            PaymentYearMonth = nextMonth.ToString("yyyy-MM"), PaymentDay = 9, StatementDueDate = nextMonth.AddDays(8),
            Name = "Resumen futuro persistido", StatementPurchases = 2300000m, FinancedPrincipal = 6689169.60m });
        await context.SaveChangesAsync(default);
        next = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        if (next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 2)
            .Any(i => i.TcFinancedPrincipal != 0 || i.TcTotalAmount >= 4000000m))
            throw new Exception("Persisted future statement ignored the earlier projected payment");
        Console.WriteLine("PASS Calendar handler reprojects a persisted nine-million future statement");

        currentArs.RolledOverDate = DateTime.Today;
        currentArs.Active = false;
        await context.SaveChangesAsync(default);
        next = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        if (next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 2)
            .Any(i => i.TcFinancedPrincipal != 0 || i.TcTotalAmount >= 4000000m))
            throw new Exception("Current-cycle rolled state must still permit its planned payment before next month's projection");
        Console.WriteLine("PASS Current-cycle plan remains available while older rolled cycles are not another obligation");
        var monthly = await new GetProjectedBalancesHandler(context, dolar)
            .Handle(new GetProjectedBalancesQuery(1), default);
        var nextDailyPayments = next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i })
            .Where(i => i.TcAccountId.HasValue).Sum(i => i.Amount);
        if (monthly.First(m => m.Key == nextMonth.ToString("yyyy-MM")).PendingInstallments != nextDailyPayments)
            throw new Exception("Monthly projection and daily calendar disagree after rollover");
        Console.WriteLine("PASS Monthly handler agrees with daily calendar after rollover");

        currentArs.RolledOverDate = null; currentArs.Active = true;
        await context.SaveChangesAsync(default);
        context.Add(new CreditCardProjectionScenario { AccountID = 2, UserID = 1,
            YearMonth = month.ToString("yyyy-MM"), Mode = TcProjectionMode.Personalizado,
            CustomAmount = 1000000m, DistributionStrategy = TcDistributionStrategy.LumpSumBeforeDueDate });
        await context.SaveChangesAsync(default);
        next = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        if (next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.TcAccountId == 2)
            .Any(i => i.TcFinancedPrincipal != 5689169.60m))
            throw new Exception("Calendar handler must carry only the remainder after a personalized million payment");
        if (await context.FixedExpense.Where(f => f.ID == 1).Select(f => f.Amount).SingleAsync() != 6689169.60m)
            throw new Exception("Planning changed the real statement balance");
        Console.WriteLine("PASS Calendar handler carries partial plan remainder without altering real debt");
        source.Name = "Santander débito";
        source.Balance = -1000m;
        context.Add(new Account { ID = 4, UserID = 1, Name = "Otra cuenta", Currency = "ARS",
            Type = AccountType.Banco, Balance = 20000000m });
        context.Add(new AccountInterestSetting { AccountID = 1, UserID = 1, Enabled = true,
            InterestRate = .779m, ApplyVat = true, VatRate = .21m,
            ApplyStampTax = true, StampTaxAnnualRate = .012m });
        context.Add(new AccountInterestDailyLog { AccountID = 1, UserID = 1, Date = month,
            DailyInterest = 3m, Balance = -1000m });
        context.Add(new TmpTransaction { ID = 10, UserID = 1, AccountID = 1, CategoryID = 1,
            Description = "Reprogramado", Amount = 100000m, Currency = "ARS", DateTransaction = nextMonth.AddDays(1) });
        context.Add(new ProjectionScheduleOverride { UserID = 1, SourceType = "Planificado", SourceID = 10,
            YearMonth = nextMonth.ToString("yyyy-MM"), OriginalDay = 2, TargetDay = 20 });
        await context.SaveChangesAsync(default);
        current = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month), default);
        if (current.ReferenceAccountId != 1 || (DateTime.Today.Day > 1 && current.Days.First().AccountBalances.First(a => a.AccountId == 1).AccruedInterest != 3m)
            || current.Days.Any(d => d.AccountBalances.First(a => a.AccountId == 1).InterestIsEstimated != (d.Day >= DateTime.Today.Day)))
            throw new Exception("Current month must use Santander reference and actual accrued interest only");
        Console.WriteLine("PASS Current month uses actual accrual only, not hypothetical current-month balances");
        next = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        var plannedItem = next.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Single(x => x.SourceType == "Planificado" && x.SourceId == 10);
        if (plannedItem.Day != 20 || plannedItem.FundingAccountId != 1)
            throw new Exception("Funding assignment must follow rescheduled calendar items");
        var expectedInterest = next.Days.Sum(d => Math.Round(Math.Min(2000000m, Math.Max(0m, -d.AccountBalances.First(a => a.AccountId == 1).Balance)) * .779m / 365m, 2));
        var last = next.Days.Last().AccountBalances.First(a => a.AccountId == 1);
        if (last.AccruedInterest != expectedInterest || last.Vat != Math.Round(expectedInterest * .21m, 2)
            || last.StampTax <= 0 || !last.InterestIsEstimated || next.Days.Any(d => d.Balance != d.AccountBalances.First(a => a.AccountId == 1).Balance))
            throw new Exception("Future daily account balances and accrual must agree without compensating positive other accounts");
        Console.WriteLine("PASS Future accrual follows exact per-account daily calendar balances including moved items");
        var consolidated = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month, 0), default);
        if (consolidated.Days.Last().Balance != consolidated.Days.Last().AccountBalances.Sum(a => a.Balance)
            || consolidated.Days.Last().AccountBalances.First(a => a.AccountId == 1).AccruedInterest != expectedInterest)
            throw new Exception("Reference selection must never change funding or overdraft calculation");
        Console.WriteLine("PASS Consolidated selector changes display only, never the overdraft calculation");
        var following = nextMonth.AddMonths(1);
        var future = await handler.Handle(new GetDailyBalancesQuery(1, following.Year, following.Month), default);
        var charges = future.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "InteresEstimado" && i.FundingAccountId == 1).ToList();
        if (charges.Count != 3 || charges.Sum(i => i.Amount) != last.AccruedInterest + last.Vat + last.StampTax)
            throw new Exception("Next-month interest, VAT and stamp must be included exactly once");
        Console.WriteLine("PASS Future fees carry interest, VAT and stamp once to the following month");
        context.Add(new Category { ID = 20, Name = "Otra categoría", Type = "Gasto" });
        context.AddRange(
            new Budget { ID = 1, UserID = 1, CategoryID = 1, PeriodYear = month.Year, PeriodMonth = month.Month, AmountLimit = 3000000m },
            new Budget { ID = 2, UserID = 1, CategoryID = 20, PeriodYear = month.Year, PeriodMonth = month.Month, AmountLimit = 100m });
        context.AddRange(
            new Transaction { ID = 50, AccountID = 1, CategoryID = 1, Date = month, Amount = 200m, Description = "Consumo real" },
            new Transaction { ID = 51, AccountID = 1, CategoryID = 1, Date = month, Amount = 10000m, FixedExpenseID = 1, Description = "Pago TC" },
            new Transaction { ID = 52, AccountID = 1, CategoryID = 20, Date = month, Amount = 120m, Description = "Otra categoría" },
            new Transaction { ID = 53, AccountID = 1, CategoryID = 1, Date = nextMonth, Amount = 999m, Description = "Otro mes" });
        // Las compras existentes eran anteriores: moverlas al período bajo prueba.
        foreach (var purchase in context.CreditCardTransaction.Local) purchase.TransactionDate = month;
        await context.SaveChangesAsync(default);
        var budgetHandler = new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetTabHandler(context, dolar);
        var budgets = await budgetHandler.Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(1, month.Month, month.Year), default);
        if (budgets.Single(b => b.ID == 1).Spent != 2398435m || budgets.Single(b => b.ID == 2).Remaining != -20m)
            throw new Exception("Budgets must track categories/month, convert USD and exclude card bill payment and planned movements");
        Console.WriteLine("PASS Budgets track actual category consumption in ARS without counting card payments or plans twice");
        context.Transaction.Remove(context.Transaction.Local.Single(t => t.ID == 50));
        await context.SaveChangesAsync(default);
        budgets = await budgetHandler.Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(1, month.Month, month.Year), default);
        if (budgets.Single(b => b.ID == 1).Spent != 2398235m || budgets.Single(b => b.ID == 2).PercentageVisual != 100)
            throw new Exception("Budget recalculation after deletion and excess bar cap are incorrect");
        Console.WriteLine("PASS Budget deletion recalculates remaining and over-budget bar remains capped");
        var edited = context.Transaction.Local.Single(t => t.ID == 52);
        edited.CategoryID = 1;
        edited.Amount = 300m;
        await context.SaveChangesAsync(default);
        budgets = await budgetHandler.Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(1, month.Month, month.Year), default);
        var details = await new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetDetailsHandler(context, dolar, new BudgetUser())
            .Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetDetailsQuery(1), default);
        if (budgets.Single(b => b.ID == 1).Spent != 2398535m || budgets.Single(b => b.ID == 2).Spent != 0
            || details == null || details.Items.Sum(i => i.Amount) != budgets.Single(b => b.ID == 1).Spent)
            throw new Exception("Editing category/amount must update both budgets and their matching detail in ARS");
        Console.WriteLine("PASS Editing category and amount updates budgets and reconciles exact detail total");
        await new SistemaGastos.Application.Features.Budgets.Handlers.SaveBudgetHandler(context)
            .Handle(new SistemaGastos.Application.Features.Budgets.Commands.SaveBudgetCommand(
                new SistemaGastos.Application.DTOs.SaveBudgetDto(1, 1, 3000000m, month.Month, month.Year, "Daily"), 1), default);
        budgets = await budgetHandler.Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(1, month.Month, month.Year), default);
        var distributed = budgets.Single(b => b.ID == 1);
        if (distributed.DistributionMode != "Daily" || distributed.DailyAvailable.Keys.Any(day => day < DateTime.Today.Day)
            || distributed.DailyAvailable.Values.Sum() != distributed.Remaining)
            throw new Exception("Persisted daily distribution must allocate the exact remaining budget only from today");
        Console.WriteLine("PASS Budget distribution persists and allocates exact remaining cents only to available dates");
        var split = SistemaGastos.Application.Helpers.BudgetDistributionHelper.Distribute(100m, "Selected", "1,1,15,31", 2026, 12, new DateTime(2026, 12, 1));
        if (split.Count != 3 || split.Values.Sum() != 100m || split[1] != 33.34m)
            throw new Exception("Selected days must deduplicate and distribute rounding remainder exactly");
        var weekdays = SistemaGastos.Application.Helpers.BudgetDistributionHelper.Distribute(100m, "Weekdays", null, 2026, 12, new DateTime(2026, 12, 1));
        if (weekdays.Keys.Any(day => new DateTime(2026, 12, day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            || weekdays.Values.Sum() != 100m
            || SistemaGastos.Application.Helpers.BudgetDistributionHelper.Distribute(-1m, "Daily", null, 2026, 12, new DateTime(2026, 12, 1)).Count != 0)
            throw new Exception("Weekday and over-budget distributions are incorrect");
        Console.WriteLine("PASS Selected days, cents, weekdays and exhausted budgets are correct");
        var invalidRejected = false;
        try { SistemaGastos.Application.Helpers.BudgetDistributionHelper.ParseDays("31", 2026, 2); }
        catch (InvalidOperationException) { invalidRejected = true; }
        if (!invalidRejected || SistemaGastos.Application.Helpers.BudgetDistributionHelper.Distribute(100m, "Daily", null, 2026, 2, new DateTime(2026, 3, 1)).Count != 0)
            throw new Exception("Short months and historical months must not receive invalid allocations");
        Console.WriteLine("PASS Invalid dates are rejected and historical months do not gain future available budgets");
        context.Add(new Transaction { ID = 70, AccountID = 1, CategoryID = 1, Date = month,
            Amount = 500m, Description = "Nuevo consumo distribuido" });
        await context.SaveChangesAsync(default);
        budgets = await budgetHandler.Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(1, month.Month, month.Year), default);
        var refreshedDistribution = budgets.Single(b => b.ID == 1);
        if (refreshedDistribution.DailyAvailable.Values.Sum() != distributed.Remaining - 500m
            || refreshedDistribution.Limit != distributed.Limit)
            throw new Exception("New real consumption must reduce the distributed remaining, never change the budget limit");
        Console.WriteLine("PASS New consumption dynamically redistributes remaining while preserving the original limit");
        var storedBudget = context.Budget.Local.Single(b => b.ID == 1);
        storedBudget.DistributionMode = "None";
        await context.SaveChangesAsync(default);
        var withoutBudget = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month), default);
        storedBudget.DistributionMode = "Daily";
        await context.SaveChangesAsync(default);
        var withBudget = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month), default);
        var allocated = withBudget.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "Presupuesto").Sum(i => i.Amount);
        if (allocated != refreshedDistribution.Remaining || withoutBudget.Days.Last().Balance - withBudget.Days.Last().Balance != allocated
            || withBudget.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Any(i => i.SourceType == "Presupuesto" && i.FundingAccountId != 1)
            || source.Balance != -1000m)
            throw new Exception("Budget allocation must reduce projected Santander balance exactly once without mutating real balance");
        Console.WriteLine("PASS Distributed budget reduces daily projected balance exactly once and preserves real bank balance");
        context.Add(new TmpTransaction { ID = 80, UserID = 1, AccountID = 1, CategoryID = 1,
            DateTransaction = DateTime.Today, Amount = 1000m, Currency = "ARS", Description = "Plan dentro del presupuesto" });
        await context.SaveChangesAsync(default);
        var withCommittedPlan = await handler.Handle(new GetDailyBalancesQuery(1, month.Year, month.Month), default);
        if (withCommittedPlan.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "Presupuesto").Sum(i => i.Amount) != allocated - 1000m
            || withCommittedPlan.Days.Last().Balance != withBudget.Days.Last().Balance)
            throw new Exception("A matching planned expense must replace part of the budget, not subtract twice");
        Console.WriteLine("PASS Matching planned expense replaces the same budget reservation without duplicate cashflow");
        var futureWithoutBudget = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        context.Add(new Budget { ID = 90, UserID = 1, CategoryID = 1, PeriodMonth = nextMonth.Month,
            PeriodYear = nextMonth.Year, AmountLimit = 1000000m, DistributionMode = "Daily" });
        await context.SaveChangesAsync(default);
        var futureWithBudget = await handler.Handle(new GetDailyBalancesQuery(1, nextMonth.Year, nextMonth.Month), default);
        var futureAllocated = futureWithBudget.Days.SelectMany(d => d.Items).SelectMany(i => i.TcComponents.Count > 0 ? i.TcComponents : new() { i }).Where(i => i.SourceType == "Presupuesto").Sum(i => i.Amount);
        if (futureAllocated != 899001m || futureWithoutBudget.Days.Last().Balance - futureWithBudget.Days.Last().Balance != futureAllocated
            || futureWithBudget.Days.Last().AccountBalances.First(a => a.AccountId == 1).AccruedInterest
                <= futureWithoutBudget.Days.Last().AccountBalances.First(a => a.AccountId == 1).AccruedInterest)
            throw new Exception("Future budgets must reduce daily cashflow after real/planned consumption and increase projected overdraft accrual");
        Console.WriteLine("PASS Future budget affects daily balances and overdraft accrual, net of real and planned category expenses");
        var deleteBudget = new SistemaGastos.Application.Features.Budgets.Handlers.DeleteBudgetHandler(context);
        if (await deleteBudget.Handle(new SistemaGastos.Application.Features.Budgets.Commands.DeleteBudgetCommand(1, 2, month.Month, month.Year), default)
            || await deleteBudget.Handle(new SistemaGastos.Application.Features.Budgets.Commands.DeleteBudgetCommand(1, 1, nextMonth.Month, nextMonth.Year), default))
            throw new Exception("Budget deletion must reject a different user or selected period");
        Console.WriteLine("PASS Budget deletion rejects other users and other selected periods");
        if (!await deleteBudget.Handle(new SistemaGastos.Application.Features.Budgets.Commands.DeleteBudgetCommand(1, 1, month.Month, month.Year), default)
            || !await context.Budget.AnyAsync(b => b.ID == 90))
            throw new Exception("Deleting this month's budget must preserve next month's budget");
        Console.WriteLine("PASS Budget deletion removes only the selected month and preserves the next month");
        var selectedMonthForm = await new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetFormHandler(context, new BudgetUser())
            .Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetFormQuery(null, nextMonth.Month, nextMonth.Year), default);
        if (selectedMonthForm.Month != nextMonth.Month || selectedMonthForm.Year != nextMonth.Year || selectedMonthForm.BudgetData != null)
            throw new Exception("New budget form must use the selected month/year");
        Console.WriteLine("PASS New budget form uses the selected future month and year");
    }

    private sealed class BudgetUser : ICurrentUserService { public int? UserId => 1; public string? Username => "test"; public bool IsAuthenticated => true; public bool IsAdmin => false; }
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
