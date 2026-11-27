using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using System.Globalization;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class GetProjectedBalancesHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<GetProjectedBalancesQuery, List<MonthlyBalanceDto>>
{
    public async Task<List<MonthlyBalanceDto>> Handle(GetProjectedBalancesQuery request, CancellationToken cancellationToken)
    {
        var fechaActual = DateTime.Now;

        // El call HTTP al dólar corre en paralelo con las queries de DB.
        // EF Core DbContext no es thread-safe: las queries de DB van secuenciales.
        var dolarTask = dolarService.GetDolarBolsaAsync();

        var accounts = await context.Account
            .Where(a => a.UserID == request.UserID)
            .ToListAsync(cancellationToken);
        var tcScenarios = await context.CreditCardProjectionScenario.AsNoTracking()
            .Where(s => s.UserID == request.UserID).ToListAsync(cancellationToken);
        var scheduleOverrides = await context.ProjectionScheduleOverride.AsNoTracking()
            .Where(s => s.UserID == request.UserID).ToListAsync(cancellationToken);

        var manualProjections = await context.TmpTransaction
            .Include(t => t.Category)
            .Where(t => t.UserID == request.UserID && t.DateTransaction.HasValue)
            .ToListAsync(cancellationToken);

        var cardTransactions = await context.CreditCardTransaction
            .Include(t => t.Account)
            .Include(t => t.Category)
            .Include(t => t.SharedWith)
            .Where(t => t.Account.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        // Misma fuente que las cards del módulo de tarjetas de crédito.
        var currentCardTotals = cardTransactions
            .GroupBy(t => t.AccountID)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        var allFixedExpenses = await context.FixedExpense
            .Include(f => f.Loan)
            .AsNoTracking()
            .Include(f => f.Category)
            .Where(f => f.UserID == request.UserID && (f.Active
                || (f.CreditCardAccountID.HasValue && (f.RolledOverDate.HasValue || f.LastGeneratedDate.HasValue))))
            .ToListAsync(cancellationToken);

        var settledInterestPeriods = await InterestExpenseHelper.SettledPeriodsAsync(context,request.UserID,cancellationToken);
        allFixedExpenses = allFixedExpenses.Where(f=>!InterestExpenseHelper.IsSettledPeriod(f,settledInterestPeriods)).ToList();

        var creditCardExpenseIds = allFixedExpenses
            .Where(f => f.CreditCardAccountID.HasValue)
            .Select(f => f.ID)
            .ToList();
        var creditCardStatementPayments = await context.Transaction
            .AsNoTracking()
            .Where(t => t.FixedExpenseID.HasValue && creditCardExpenseIds.Contains(t.FixedExpenseID.Value))
            .Select(t => new { FixedExpenseID = t.FixedExpenseID!.Value, t.Date, t.Amount })
            .ToListAsync(cancellationToken);

        var paidFixedExpenses = await context.Transaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID
                     && t.FixedExpenseID != null
                     && (t.FixedExpense!.CreditCardAccountID == null || t.FixedExpense.Amount <= 0))
            .Select(t => new { t.ID, ExpenseID = t.FixedExpenseID, Year = t.Date.Year, Month = t.Date.Month })
            .ToListAsync(cancellationToken);

        var allFixedIncomes = await context.FixedIncome
            .AsNoTracking()
            .Where(f => f.UserID == request.UserID && f.Active)
            .ToListAsync(cancellationToken);

        var receivedFixedIncomes = await context.Transaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID && t.FixedIncomeID != null)
            .Select(t => new { t.ID, IncomeID = t.FixedIncomeID, Year = t.Date.Year, Month = t.Date.Month })
            .ToListAsync(cancellationToken);

        paidFixedExpenses = paidFixedExpenses.Select(p => {
            var managed=scheduleOverrides.FirstOrDefault(o=>o.SourceType=="Gestionado:GastoFijo" && o.SourceID==p.ExpenseID && o.Amount==p.ID);
            var date=managed==null?new DateTime(p.Year,p.Month,1):DateTime.ParseExact(managed.YearMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            return new {p.ID,p.ExpenseID,Year=date.Year,Month=date.Month};
        }).ToList();
        receivedFixedIncomes = receivedFixedIncomes.Select(p => {
            var managed=scheduleOverrides.FirstOrDefault(o=>o.SourceType=="Gestionado:IngresoFijo" && o.SourceID==p.IncomeID && o.Amount==p.ID);
            var date=managed==null?new DateTime(p.Year,p.Month,1):DateTime.ParseExact(managed.YearMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            return new {p.ID,p.IncomeID,Year=date.Year,Month=date.Month};
        }).ToList();

        decimal cotizacionDolar = await dolarTask;
        var carriedPending = await OverdueProjectionHelper.LoadAsync(context,request.UserID,fechaActual.Date,cotizacionDolar,cancellationToken);

        // ====================================================================
        // 1. CALCULAR SALDO INICIAL
        // ====================================================================
        var saldoLiquidezARS = accounts
            .Where(a => a.Type != AccountType.TarjetaCredito && a.Currency == "ARS")
            .Sum(a => a.Balance);

        var saldoLiquidezUSD = accounts
            .Where(a => a.Type != AccountType.TarjetaCredito && (a.Currency == "USD" || a.Currency == "USDT"))
            .Sum(a => a.Balance);

        decimal saldoInicialTotal = saldoLiquidezARS + (saldoLiquidezUSD * cotizacionDolar);

        // ====================================================================
        // 6. CALCULAR BALANCES MENSUALES (12 MESES)
        // ====================================================================
        var debtPlans = await context.PersonalDebtPlan.AsNoTracking()
            .Where(p => !p.Completed && p.Date >= fechaActual.Date && context.PersonalDebt.Any(d => d.ID == p.PersonalDebtID && d.UserID == request.UserID && !d.Archived))
            .ToListAsync(cancellationToken);
        var startDate = new DateTime(fechaActual.Year, fechaActual.Month, 1);
        var balances = new List<MonthlyBalanceDto>();
        decimal acumulado = saldoInicialTotal;
        var projectedCardStates = new Dictionary<int, CreditCardProjectionHelper.StatementState>();
        foreach (var cc in accounts.Where(a => a.Type == AccountType.TarjetaCredito))
        {
            var previous = allFixedExpenses.Where(f => f.CreditCardAccountID == cc.ID
                    && f.PaymentYearMonth != null
                    && string.CompareOrdinal(f.PaymentYearMonth, startDate.ToString("yyyy-MM")) <= 0)
                .OrderByDescending(f => f.PaymentYearMonth).FirstOrDefault();
            if (previous != null)
                projectedCardStates[cc.ID] = new(previous, creditCardStatementPayments
                    .Where(p => p.FixedExpenseID == previous.ID)
                    .Select(p => (p.Date, cc.Currency == "USD" ? p.Amount / cotizacionDolar : p.Amount)).ToList());
        }

        for (int i = 0; i < 12; i++)
        {
            var m = startDate.AddMonths(i);
            if (m > startDate)
                await CreditCardUsdPesificationHelper.ConvertProjectedRemaindersAsync(
                    accounts.Where(a => a.Type == AccountType.TarjetaCredito), projectedCardStates,
                    dolarService, fechaActual, cotizacionDolar);
            var key = $"{m.Year}-{m.Month:D2}";

            decimal RemainingPlan(decimal amount, int day, int? end, string? excluded, string source, long id)
            {
                return DistributionHelper.Distribute(amount, day, end, DistributionHelper.ParseExcludedDays(excluded),
                    DateTime.DaysInMonth(m.Year, m.Month)).Where(p =>
                    {
                        var moved = scheduleOverrides.FirstOrDefault(o => o.SourceType == source && o.SourceID == id
                            && o.YearMonth == key && o.OriginalDay == p.Key);
                        var target = moved?.TargetDay ?? p.Key;
                        return !scheduleOverrides.Any(o=>o.YearMonth==key && (o.SourceType=="Omitido:"+source || o.SourceType=="Gestionado:"+source)
                            && o.SourceID==id && o.OriginalDay==target);
                    }).Sum(p => p.Value);
            }

            // ────────────────────────────────────────────────────────────
            // A. PROYECCIONES MANUALES DEL MES (con conversión USD→ARS)
            // ────────────────────────────────────────────────────────────
            var monthTrans = manualProjections
                .Where(t => t.DateTransaction.Value.Year == m.Year && t.DateTransaction.Value.Month == m.Month)
                .ToList();

            decimal ingresos = monthTrans
                .Where(t => t.Category.Type == "Ingreso")
                .Sum(t => RemainingPlan(t.Currency == "USD" ? t.Amount * cotizacionDolar : t.Amount, t.DateTransaction!.Value.Day, t.DistributionEndDay, t.ExcludedDays, "Planificado", t.ID));

            decimal manualGastos = monthTrans
                .Where(t => t.Category.Type == "Gasto")
                .Sum(t => RemainingPlan(t.Currency == "USD" ? t.Amount * cotizacionDolar : t.Amount, t.DateTransaction!.Value.Day, t.DistributionEndDay, t.ExcludedDays, "Planificado", t.ID));

            if (i == 0) { ingresos += carriedPending.Where(p=>p.IsIncome).Sum(p=>p.Amount); manualGastos += carriedPending.Where(p=>!p.IsIncome).Sum(p=>p.Amount); }

            decimal gastos = manualGastos + debtPlans.Where(p => p.Date.Year == m.Year && p.Date.Month == m.Month).Sum(p => p.Amount);

            // ────────────────────────────────────────────────────────────
            // B. GASTOS FIJOS DEL MES (con StartDate y conversión USD)
            // ────────────────────────────────────────────────────────────
            var daysInMonth = DateTime.DaysInMonth(m.Year, m.Month);
            var paidThisMonthIds = paidFixedExpenses
                .Where(p => p.Year == m.Year && p.Month == m.Month)
                .Select(p => p.ExpenseID)
                .ToList();

            var fixedExpensesOfMonth = allFixedExpenses
                .Where(f => f.PaymentDay > 0
                         && (!f.CreditCardAccountID.HasValue || ((!f.RolledOverDate.HasValue || string.CompareOrdinal(f.PaymentYearMonth, startDate.ToString("yyyy-MM")) >= 0) && f.Amount > 0))
                         && !paidThisMonthIds.Contains(f.ID)
                         && (f.PaymentYearMonth == null || f.PaymentYearMonth == key)
                         && (f.LoanID == null || LoanProjectionHelper.InstallmentForMonth(f, m.Year, m.Month).HasValue)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m))
                .ToList();

            // Los pagos de TC se incorporan una sola vez desde su planificación.
            decimal gastosFixosDelMes = fixedExpensesOfMonth
                .Where(f => f.CreditCardAccountID == null)
                .Sum(f => RemainingPlan(MonthlyProjectionHelper.Amount(scheduleOverrides.Where(o => o.YearMonth == key), "GastoFijo", f.ID, f.Amount) * (f.Currency == "USD" ? cotizacionDolar : 1m), f.PaymentDay, f.DistributionEndDay, f.ExcludedDays, "GastoFijo", f.ID));
            gastos += gastosFixosDelMes;

            // ────────────────────────────────────────────────────────────
            // B2. INGRESOS FIJOS DEL MES (con StartDate y conversión USD)
            // ────────────────────────────────────────────────────────────
            var receivedThisMonthIds = receivedFixedIncomes
                .Where(p => p.Year == m.Year && p.Month == m.Month)
                .Select(p => p.IncomeID)
                .ToList();

            var fixedIncomesOfMonth = allFixedIncomes
                .Where(f => f.ReceiptDay > 0 && f.PersonID == null
                         && (f.CollectionYearMonth == null || f.CollectionYearMonth == key)
                         && (!receivedThisMonthIds.Contains(f.ID) || f.DistributionEndDay.HasValue)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m))
                .ToList();

            decimal ingresosRecurrentesDelMes = fixedIncomesOfMonth.Sum(f =>
            {
                var totalArs = MonthlyProjectionHelper.Amount(scheduleOverrides.Where(o => o.YearMonth == key), "IngresoFijo", f.ID, f.Amount) * (f.Currency == "USD" ? cotizacionDolar : 1m);
                var received = f.ReceiptProgressYearMonth == key ? f.ReceivedAmount : 0m;
                return RemainingPlan(Math.Max(0, totalArs - received), f.ReceiptDay, f.DistributionEndDay, f.ExcludedDays, "IngresoFijo", f.ID);
            });
            ingresos += ingresosRecurrentesDelMes;

            // ────────────────────────────────────────────────────────────
            // C/D. TARJETAS: resumen próximo + proyección futura
            // ────────────────────────────────────────────────────────────
            decimal pendingInstallments = 0m;
            bool hasCreditCardPayment = monthTrans.Any(t => t.Category.Type == "Gasto"
                && !string.IsNullOrEmpty(t.Description)
                && t.Description.Contains("Total TC", StringComparison.OrdinalIgnoreCase));
            foreach (var cardAccount in accounts.Where(a => a.Type == AccountType.TarjetaCredito))
            {
                var statement = fixedExpensesOfMonth.FirstOrDefault(f => f.CreditCardAccountID == cardAccount.ID);
                var currencyRate = cardAccount.Currency == "USD" ? cotizacionDolar : 1m;
                if (statement != null && m > startDate
                    && projectedCardStates.TryGetValue(cardAccount.ID, out var projectedPrevious))
                    statement = CreditCardProjectionHelper.ReprojectExistingStatement(cardAccount, statement, m,
                        projectedPrevious, creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID)
                            .Sum(p => p.Amount) / currencyRate);
                if (statement == null)
                {
                    var immediateDueMonth = startDate.AddMonths(Math.Max(1, cardAccount.DueMonthOffset ?? 1));
                    if (m < immediateDueMonth) continue;
                    var purchases = cardTransactions.Where(t => t.AccountID == cardAccount.ID)
                        .Sum(t => CreditCardProjectionHelper.GetAmountDueArs(t, m, startDate, 1m));
                    projectedCardStates.TryGetValue(cardAccount.ID, out var previous);
                    statement = CreditCardProjectionHelper.ProjectNextStatement(cardAccount, m, purchases, previous,
                        purchaseBuckets: CreditCardMinimumHelper.Classify(cardTransactions.Where(t=>t.AccountID==cardAccount.ID),m,startDate),
                        additionalCharges: CreditCardMinimumHelper.EstimateUsdCharges(cardAccount,cardTransactions,m,startDate,cotizacionDolar));
                }
                var scenario = tcScenarios.FirstOrDefault(x => x.AccountID == cardAccount.ID && x.YearMonth == key);
                var plansArs = CreditCardProjectionHelper.GetPlannedPaymentsArs(
                    cardAccount, statement, m, fechaActual.Date, scenario, cotizacionDolar,
                    creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID).Sum(p => p.Amount));
                var plansNative = plansArs.Select(p =>
                {
                    var dateOverride = scheduleOverrides.FirstOrDefault(x => x.SourceType == "TarjetaCredito"
                        && x.SourceID == cardAccount.ID && x.YearMonth == key && x.OriginalDay == p.Date.Day);
                    var date = dateOverride == null ? p.Date : m.AddDays(Math.Clamp(dateOverride.TargetDay, 1, daysInMonth) - 1);
                    return (Date: date.Date < fechaActual.Date ? fechaActual.Date : date, Amount: p.Amount / currencyRate);
                }).ToList();
                pendingInstallments += plansNative.Sum(p => p.Amount * currencyRate);
                var actual = creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID)
                    .Select(p => (p.Date, p.Amount / currencyRate));
                projectedCardStates[cardAccount.ID] = CreditCardProjectionHelper.ApplyPlannedPayments(
                    statement, actual, plansNative);
            }
            gastos += pendingInstallments;

            // ────────────────────────────────────────────────────────────
            // E. PERSONAS: atribuciones como ingreso del mes
            //    Lógica: si Juan debe el 50% de Netflix ($500), esos $250
            //    son un ingreso efectivo ese mes (él te los reintegrará).
            // ────────────────────────────────────────────────────────────
            var personAccounts = await new SistemaGastos.Application.Features.Persons.Handlers.GetPersonAccountsHandler(context, dolarService)
                .Handle(new SistemaGastos.Application.Features.Persons.Queries.GetPersonAccountsQuery(request.UserID, m.Year, m.Month, ReferenceIsCollectionMonth: true), cancellationToken);
            decimal personsReceivable = personAccounts.Where(p => p.CollectionDay.HasValue && p.NetOwed > 0
                && RemainingPlan(1m, Math.Clamp(p.CollectionDay.Value, 1, daysInMonth), null, null, "Personas", p.PersonID) > 0
                && (string.IsNullOrEmpty(p.CollectionFrom) || string.CompareOrdinal(p.CollectionFrom, key) <= 0))
                .Sum(p => p.NetOwed);

            // Las atribuciones a personas son ingresos efectivos del mes
            ingresos += personsReceivable;

            // ────────────────────────────────────────────────────────────
            // F. CALCULAR BALANCE ACUMULADO
            // ────────────────────────────────────────────────────────────
            // E. BALANCE ACUMULADO
            // gastos = manuales + fijos (sin TC); TC separado en pendingInstallments
            // ────────────────────────────────────────────────────────────
            decimal neto = ingresos - gastos;
            acumulado += neto;

            // ────────────────────────────────────────────────────────────
            // G. CONSTRUIR DTO CON FORMATO
            // F. CONSTRUIR DTO
            // ────────────────────────────────────────────────────────────
            var culture = new CultureInfo("es-AR");
            balances.Add(new MonthlyBalanceDto
            {
                Key = key,
                Label = m.ToString("MMM yy", culture).ToUpper(),
                Month = m.Month,
                Year = m.Year,
                Income = ingresos,
                IncomeFmt = ingresos.ToString("C", culture),
                Expense = gastos,
                ExpenseFmt = gastos.ToString("C", culture),
                ManualExpenses = manualGastos,
                ManualExpensesFmt = manualGastos.ToString("C", culture),
                FixedExpenses = gastosFixosDelMes,
                FixedExpensesFmt = gastosFixosDelMes.ToString("C", culture),
                PendingInstallments = pendingInstallments,
                InstallmentsFmt = pendingInstallments.ToString("C", culture),
                HasCreditCardPayment = hasCreditCardPayment,
                PersonsReceivable = personsReceivable,
                PersonsReceivableFmt = personsReceivable.ToString("C", culture),
                Balance = acumulado,
                BalanceFmt = acumulado.ToString("C", culture),
                DolarRate = cotizacionDolar
            });
        }

        return balances;
    }

    private bool SameMonth(DateTime a, DateTime b) => a.Year == b.Year && a.Month == b.Month;
    private int MonthDiff(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + (to.Month - from.Month);
}
