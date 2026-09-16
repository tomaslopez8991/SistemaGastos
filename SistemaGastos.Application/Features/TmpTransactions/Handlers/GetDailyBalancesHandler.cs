using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using System.Globalization;
using System.Text.Json;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class GetDailyBalancesHandler(
    IApplicationDbContext context,
    IDolarService dolarService,
    IAccountInterestService accountInterestService)
    : IRequestHandler<GetDailyBalancesQuery, DailyCalendarDto>
{
    /// <summary>Día de vencimiento a usar cuando la cuenta de TC no tiene DueDay configurado.</summary>
    private const int FallbackDueDay = 10;

    public async Task<DailyCalendarDto> Handle(GetDailyBalancesQuery request, CancellationToken cancellationToken)
    {
        await accountInterestService.RunAccrualAsync(cancellationToken);
        var fechaActual = DateTime.Now;
        var culture = new CultureInfo("es-AR");

        // El call HTTP al dólar corre en paralelo con las queries de DB.
        // EF Core DbContext no es thread-safe: las queries de DB van secuenciales.
        var dolarTask = dolarService.GetDolarBolsaAsync();

        var accounts = await context.Account
            .Where(a => a.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        var tcScenarios = await context.CreditCardProjectionScenario
            .AsNoTracking()
            .Where(x => x.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        var scheduleOverrides = await context.ProjectionScheduleOverride
            .AsNoTracking()
            .Where(x => x.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        var manualProjections = await context.TmpTransaction
            .Include(t => t.Category)
            .Where(t => t.UserID == request.UserID && t.DateTransaction.HasValue)
            .ToListAsync(cancellationToken);

        var cardTransactions = await context.CreditCardTransaction
            .Include(t => t.Account)
            .Include(t => t.Category)
            .Include(t => t.SharedWith).ThenInclude(s => s.Person)
            .Where(t => t.Account.UserID == request.UserID)
            .ToListAsync(cancellationToken);

        // Misma fuente que GetCreditCardTotalsHandler: los consumos vigentes del módulo TC.
        var currentCardTotals = cardTransactions
            .GroupBy(t => t.AccountID)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        var allFixedExpenses = await context.FixedExpense
            .AsNoTracking()
            .Include(f => f.Category)
            .Include(f => f.Person)
            .Where(f => f.UserID == request.UserID && f.Active)
            .ToListAsync(cancellationToken);

        var creditCardExpenseIds = allFixedExpenses
            .Where(f => f.CreditCardAccountID.HasValue)
            .Select(f => f.ID)
            .ToList();
        var creditCardStatementPayments = await context.Transaction
            .AsNoTracking()
            .Where(t => t.FixedExpenseID.HasValue && creditCardExpenseIds.Contains(t.FixedExpenseID.Value))
            .Select(t => new { FixedExpenseID = t.FixedExpenseID!.Value, t.Date, t.Amount })
            .ToListAsync(cancellationToken);

        // Cuentas TC que ya tienen un registro de pago generado para un mes específico.
        // Clave: "{ccAccountId}_{YYYY-MM}" — usada en Section C para no duplicar en el calendario.
        var closedTcKeys = allFixedExpenses
            .Where(f => f.CreditCardAccountID.HasValue && !string.IsNullOrEmpty(f.PaymentYearMonth))
            .Select(f => $"{f.CreditCardAccountID}_{f.PaymentYearMonth}")
            .ToHashSet();

        var paidFixedExpenses = await context.Transaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID
                     && t.FixedExpenseID != null
                     && (t.FixedExpense!.CreditCardAccountID == null || t.FixedExpense.Amount <= 0))
            .Select(t => new { ExpenseID = t.FixedExpenseID, Year = t.Date.Year, Month = t.Date.Month })
            .ToListAsync(cancellationToken);

        var allFixedIncomes = await context.FixedIncome
            .AsNoTracking()
            .Where(f => f.UserID == request.UserID && f.Active)
            .ToListAsync(cancellationToken);

        var personsWithCollection = await context.Person
            .Where(p => p.UserID == request.UserID && p.Active && p.CollectionDay != null)
            .ToListAsync(cancellationToken);

        var interestSettings = await context.AccountInterestSetting
            .AsNoTracking()
            .Where(s => s.UserID == request.UserID && s.Enabled)
            .ToListAsync(cancellationToken);

        var receivedFixedIncomes = await context.Transaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID && t.FixedIncomeID != null)
            .Select(t => new { IncomeID = t.FixedIncomeID, Year = t.Date.Year, Month = t.Date.Month })
            .ToListAsync(cancellationToken);

        decimal cotizacionDolar = await dolarTask;

        // ====================================================================
        // 1. SALDO INICIAL
        // ====================================================================
        var saldoLiquidezARS = accounts
            .Where(a => a.Type != AccountType.TarjetaCredito && a.Currency == "ARS")
            .Sum(a => a.Balance);

        var saldoLiquidezUSD = accounts
            .Where(a => a.Type != AccountType.TarjetaCredito && (a.Currency == "USD" || a.Currency == "USDT"))
            .Sum(a => a.Balance);

        decimal saldoInicialTotal = saldoLiquidezARS + (saldoLiquidezUSD * cotizacionDolar);
        var projectedInterestBalances = interestSettings.ToDictionary(
            s => s.AccountID,
            s => accounts.FirstOrDefault(a => a.ID == s.AccountID)?.Balance ?? 0m);
        var projectedInterestDue = new Dictionary<(int AccountID, int Year, int Month),
            (decimal Interest, decimal Vat, decimal StampTax)>();

        var ccAccounts = accounts.Where(a => a.Type == AccountType.TarjetaCredito).ToList();
        var accruedByStatement = allFixedExpenses
            .Where(f => f.CreditCardAccountID.HasValue && f.PaymentYearMonth != null && f.Currency == "ARS")
            .GroupBy(f => (AccountID: f.CreditCardAccountID!.Value, Month: f.PaymentYearMonth!))
            .ToDictionary(g => g.Key, g => g.Sum(statement =>
            {
                var account = ccAccounts.FirstOrDefault(a => a.ID == statement.CreditCardAccountID);
                // Mientras el resumen siga pendiente, el interés devengado llega
                // hasta hoy. Las fechas antiguas podían guardar un cierre anterior
                // al vencimiento y forzar incorrectamente interés cero.
                var throughDate = fechaActual.Date;
                return CreditCardFinancingCalculator.Calculate(statement, throughDate,
                    account?.CreditCardFinancingAnnualRate ?? 0m,
                    creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID)
                        .Select(p => (p.Date, p.Amount))).Interest;
            }));
        decimal? GetAccruedInterest(int accountId, string monthKey) =>
            accruedByStatement.TryGetValue((accountId, monthKey), out var interest) ? interest : null;

        // ====================================================================
        // 2. TRANSACCIONES ATRIBUIDAS A PERSONAS (depende de personsWithCollection)
        // ====================================================================
        List<Domain.Models.Transaction> personAttributedTx = new();
        if (personsWithCollection.Count > 0)
        {
            var pIds = personsWithCollection.Select(p => p.ID).ToList();
            personAttributedTx = await context.Transaction
                .Include(t => t.Category)
                .Where(t => t.PersonID != null && pIds.Contains(t.PersonID.Value)
                         && t.Account.UserID == request.UserID)
                .ToListAsync(cancellationToken);
        }

        var personCreditCardCollections = personsWithCollection.Count == 0
            ? new List<Domain.Models.CreditCardTransactionCobro>()
            : await context.CreditCardTransactionCobro
                .Where(c => personsWithCollection.Select(p => p.ID).Contains(c.PersonID))
                .ToListAsync(cancellationToken);

        // ====================================================================
        // 3. TRANSACCIONES REALES (días pasados/mes actual)
        // ====================================================================
        var startDate     = new DateTime(fechaActual.Year, fechaActual.Month, 1);
        var requestedDate = new DateTime(request.Year, request.Month, 1);

        bool viewingPast    = requestedDate < startDate;
        bool viewingCurrent = !viewingPast && requestedDate == startDate;

        // Carga todas las transacciones desde el inicio del mes solicitado hasta hoy.
        // Para mes actual: solo las del mes actual (ya sucedidas).
        // Para mes pasado: las del mes pasado + las de todos los meses intermedios hasta hoy
        //   → permite calcular el saldo al inicio del mes pasado restando el delta acumulado.
        List<Domain.Models.Transaction> allTxsFromViewed = new();
        List<Domain.Models.Transaction> actualMonthTxs   = new();
        decimal saldoMesInicio = saldoInicialTotal;

        if (viewingPast || viewingCurrent)
        {
            allTxsFromViewed = await context.Transaction
                .Include(t => t.Category)
                .Include(t => t.Account)
                .Where(t => t.Account.UserID == request.UserID && t.Date >= requestedDate)
                .ToListAsync(cancellationToken);

            actualMonthTxs = allTxsFromViewed
                .Where(t => t.Date.Year == requestedDate.Year && t.Date.Month == requestedDate.Month)
                .ToList();

            // Saldo al inicio del mes visto = saldo actual − neto de tx desde ese mes hasta HOY (inclusive).
            // Se excluyen transacciones con fecha futura para no distorsionar el punto de partida.
            decimal netDelta = allTxsFromViewed
                .Where(t => t.Date.Date <= fechaActual.Date)
                .Sum(t => (t.Category?.Type == "Ingreso" ? 1m : -1m) * t.Amount);
            saldoMesInicio = saldoInicialTotal - netDelta;
        }

        var result = new DailyCalendarDto
        {
            Year         = requestedDate.Year,
            Month        = requestedDate.Month,
            MonthLabel   = requestedDate.ToString("MMMM yyyy", culture),
            DolarRate    = cotizacionDolar,
            IsPastMonth  = viewingPast
        };

        // ====================================================================
        // 4. RECORRER MESES HASTA EL MES SOLICITADO, ACUMULANDO SALDO
        // ====================================================================
        int monthDiff = MonthDiff(startDate, requestedDate);
        int loopFrom  = viewingPast ? monthDiff : 0;

        decimal acumulado = viewingPast ? saldoMesInicio : saldoInicialTotal;

        for (int i = loopFrom; i <= monthDiff; i++)
        {
            var m = startDate.AddMonths(i);
            var daysInMonth = DateTime.DaysInMonth(m.Year, m.Month);
            var monthKey = $"{m.Year}-{m.Month:D2}";
            var itemsByDay = new Dictionary<int, List<DailyBalanceItemDto>>();

            void AddItem(int day, string description, decimal amount, bool isIncome, string sourceType, long? sourceId = null, bool isDistributed = false, int? tcAccountId = null, decimal? tcMinimumAmount = null, decimal? tcTotalAmount = null, bool isAutomaticPersonCollection = false, TcProjectionMode? tcProjectionMode = null, decimal? tcCustomAmount = null, TcDistributionStrategy? tcDistributionStrategy = null, decimal? tcFinancedPrincipal = null, decimal? tcFinancingInterest = null, decimal? tcFinancingVat = null, decimal? tcFinancingStampTax = null, decimal? tcPaidAmount = null, bool tcIsRemainingBalance = false)
            {
                if (amount <= 0) return;

                day = Math.Clamp(day, 1, daysInMonth);
                var originalDay = day;
                var scheduleSourceType = tcAccountId.HasValue ? "TarjetaCredito" : sourceType;
                long? scheduleSourceId = tcAccountId.HasValue ? tcAccountId.Value : sourceId;
                var canReschedule = !viewingPast && scheduleSourceId.HasValue
                    && scheduleSourceType is "Planificado" or "GastoFijo" or "IngresoFijo" or "Personas" or "TarjetaCredito";
                if (canReschedule)
                {
                    var dateOverride = scheduleOverrides.FirstOrDefault(x =>
                        x.YearMonth == monthKey
                        && x.SourceType == scheduleSourceType
                        && x.SourceID == scheduleSourceId.Value
                        && x.OriginalDay == originalDay);
                    if (dateOverride is not null)
                        day = Math.Clamp(dateOverride.TargetDay, 1, daysInMonth);
                }

                if (!itemsByDay.TryGetValue(day, out var list))
                {
                    list = new List<DailyBalanceItemDto>();
                    itemsByDay[day] = list;
                }

                list.Add(new DailyBalanceItemDto
                {
                    SourceId = sourceId,
                    Description = description,
                    Amount = amount,
                    AmountFmt = amount.ToString("C", culture),
                    IsIncome = isIncome,
                    SourceType = sourceType,
                    Day = day,
                    IsDistributed = isDistributed,
                    TcAccountId = tcAccountId,
                    TcTotalAmount = tcTotalAmount,
                    IsAutomaticPersonCollection = isAutomaticPersonCollection,
                    TcMinimumAmount = tcMinimumAmount,
                    TcProjectionMode = tcProjectionMode?.ToString(),
                    TcCustomAmount = tcCustomAmount,
                    TcDistributionStrategy = tcDistributionStrategy?.ToString(),
                    TcFinancedPrincipal = tcFinancedPrincipal,
                    TcFinancingInterest = tcFinancingInterest,
                    TcFinancingVat = tcFinancingVat,
                    TcFinancingStampTax = tcFinancingStampTax,
                    TcPaidAmount = tcPaidAmount,
                    TcAccruedInterest = tcAccountId.HasValue
                        ? GetAccruedInterest(tcAccountId.Value, monthKey)
                        : null,
                    TcIsRemainingBalance = tcIsRemainingBalance,
                    CanReschedule = canReschedule,
                    ScheduleSourceType = canReschedule ? scheduleSourceType : null,
                    ScheduleSourceId = canReschedule ? scheduleSourceId : null,
                    ScheduleOriginalDay = originalDay
                });
            }

            void AddCreditCardScenario(
                Domain.Models.Account cc,
                decimal totalArs,
                long? fixedExpenseId = null,
                int? frozenDueDay = null,
                bool hasPriorPartialPayment = false,
                decimal? financedPrincipal = null,
                decimal? financingInterest = null,
                decimal? financingVat = null,
                decimal? financingStampTax = null,
                int? frozenClosingDay = null)
            {
                if (totalArs <= 0) return;

                var paidAmountArs = fixedExpenseId.HasValue
                    ? creditCardStatementPayments
                        .Where(p => p.FixedExpenseID == fixedExpenseId.Value)
                        .Sum(p => p.Amount)
                    : 0m;

                var scenario = tcScenarios.FirstOrDefault(x => x.AccountID == cc.ID && x.YearMonth == monthKey);
                var mode = scenario?.Mode ?? cc.TcProjectionMode;
                var distributionStrategy = scenario?.DistributionStrategy ?? cc.TcDistributionStrategy;
                var minimumArs = cc.EffectiveMinimumPayment.HasValue
                    ? (cc.Currency == "USD" ? cc.EffectiveMinimumPayment.Value * cotizacionDolar : cc.EffectiveMinimumPayment.Value)
                    : totalArs;
                minimumArs = Math.Min(minimumArs, totalArs);
                var accountCustomArs = cc.TcCustomPaymentAmount.HasValue
                    ? (cc.Currency == "USD" ? cc.TcCustomPaymentAmount.Value * cotizacionDolar : cc.TcCustomPaymentAmount.Value)
                    : (decimal?)null;
                var customArs = scenario?.CustomAmount ?? accountCustomArs;
                var selectedPaymentArs = mode == TcProjectionMode.Minimo
                    ? minimumArs
                    : mode == TcProjectionMode.Personalizado
                        ? Math.Min(customArs ?? totalArs, totalArs)
                        : totalArs;
                // Generated statements keep the due date captured at closing.
                var dueDay = Math.Clamp(frozenDueDay ?? cc.DueDay ?? FallbackDueDay, 1, daysInMonth);
                var isCurrentMonth = m.Year == fechaActual.Year && m.Month == fechaActual.Month;
                var overdueWithoutPayment = isCurrentMonth && fechaActual.Day > dueDay;
                var closingDay = Math.Clamp(frozenClosingDay ?? cc.ClosingDay ?? daysInMonth, 1, daysInMonth);

                if (distributionStrategy is TcDistributionStrategy.LumpSumBeforeDueDate
                    or TcDistributionStrategy.LumpSumBeforeClosingDate)
                {
                    var referenceDay = distributionStrategy == TcDistributionStrategy.LumpSumBeforeClosingDate
                        ? closingDay
                        : dueDay;
                    var targetDay = Math.Max(1, referenceDay - 1);
                    var timingLabel = distributionStrategy == TcDistributionStrategy.LumpSumBeforeClosingDate
                        ? "antes del cierre"
                        : "antes del vencimiento";
                    var paymentLabel = mode == TcProjectionMode.Personalizado
                        ? $"Pago personalizado TC {timingLabel}"
                        : mode == TcProjectionMode.Minimo
                            ? $"Mínimo TC {timingLabel}"
                            : $"Saldo TC {timingLabel}";
                    AddItem(targetDay, $"{paymentLabel} - {cc.Name} ({cc.Currency})", selectedPaymentArs, false,
                        fixedExpenseId.HasValue ? "GastoFijo" : "TarjetaCredito", fixedExpenseId,
                        tcAccountId: cc.ID, tcMinimumAmount: minimumArs, tcTotalAmount: totalArs,
                        tcProjectionMode: mode, tcCustomAmount: customArs,
                        tcDistributionStrategy: distributionStrategy,
                        tcFinancedPrincipal: financedPrincipal, tcFinancingInterest: financingInterest,
                        tcFinancingVat: financingVat, tcFinancingStampTax: financingStampTax,
                        tcPaidAmount: paidAmountArs,
                        tcIsRemainingBalance: hasPriorPartialPayment);

                    return;
                }

                var distributionStart = isCurrentMonth
                    ? Math.Max(dueDay, fechaActual.Day)
                    : dueDay;
                var label = mode == TcProjectionMode.Minimo
                    ? "Mínimo TC"
                    : mode == TcProjectionMode.Personalizado ? "Pago personalizado TC" : "Total TC";
                // Si el vencimiento/cierre ya pasó, la redistribución elegida por
                // el usuario debe poder ocupar el resto del mes visible.
                var distributionEnd = isCurrentMonth
                    && (hasPriorPartialPayment || overdueWithoutPayment || closingDay < distributionStart)
                        ? daysInMonth
                        : Math.Max(distributionStart, closingDay);
                var excludedDays = distributionStrategy == TcDistributionStrategy.Weekdays
                    ? Enumerable.Range(distributionStart, distributionEnd - distributionStart + 1)
                        .Where(day => new DateTime(m.Year, m.Month, day).DayOfWeek
                            is DayOfWeek.Saturday or DayOfWeek.Sunday)
                        .ToList()
                    : [];
                var distributed = DistributionHelper.Distribute(
                    selectedPaymentArs, distributionStart, distributionEnd, excludedDays, daysInMonth);
                foreach (var (day, amount) in distributed)
                    AddItem(day, $"{label} - {cc.Name} ({cc.Currency})", amount, false,
                        fixedExpenseId.HasValue ? "GastoFijo" : "TarjetaCredito", fixedExpenseId,
                        isDistributed: distributed.Count > 1, tcAccountId: cc.ID, tcMinimumAmount: minimumArs,
                        tcTotalAmount: totalArs, tcProjectionMode: mode, tcCustomAmount: customArs,
                        tcDistributionStrategy: distributionStrategy,
                        tcFinancedPrincipal: financedPrincipal, tcFinancingInterest: financingInterest,
                        tcFinancingVat: financingVat, tcFinancingStampTax: financingStampTax,
                        tcPaidAmount: paidAmountArs,
                        tcIsRemainingBalance: hasPriorPartialPayment);
            }

            static Dictionary<string, decimal> ParseDayOverrides(string? json)
            {
                if (string.IsNullOrEmpty(json)) return new();
                try { return JsonSerializer.Deserialize<Dictionary<string, decimal>>(json) ?? new(); }
                catch { return new(); }
            }

            // ────────────────────────────────────────────────────────────
            // A. PROYECCIONES MANUALES DEL MES
            // ────────────────────────────────────────────────────────────
            var monthTrans = manualProjections
                .Where(t => t.DateTransaction!.Value.Year == m.Year && t.DateTransaction.Value.Month == m.Month)
                .ToList();

            foreach (var t in monthTrans)
            {
                decimal amountArs = t.Currency == "USD" ? t.Amount * cotizacionDolar : t.Amount;
                bool isIncome = t.Category.Type == "Ingreso";

                var excludedDays = DistributionHelper.ParseExcludedDays(t.ExcludedDays);
                var dist = DistributionHelper.Distribute(amountArs, t.DateTransaction!.Value.Day, t.DistributionEndDay, excludedDays, daysInMonth)
                    .OrderBy(kv => kv.Key).ToList();

                bool isDistributed = dist.Count > 1;
                var overrides = ParseDayOverrides(t.DayAmountOverrides);

                foreach (var (kv, idx) in dist.Select((kv, idx) => (kv, idx)))
                {
                    var dayAmount = overrides.TryGetValue(kv.Key.ToString(), out var ov) ? ov : kv.Value;
                    var desc = isDistributed ? $"{t.Description} (día {idx + 1}/{dist.Count})" : t.Description;
                    AddItem(kv.Key, desc, dayAmount, isIncome, "Planificado", t.ID, isDistributed);
                }
            }

            bool hasCreditCardPayment = monthTrans.Any(t =>
                t.Category.Type == "Gasto"
                && !string.IsNullOrEmpty(t.Description)
                && t.Description.Contains("Total TC", StringComparison.OrdinalIgnoreCase));

            // ────────────────────────────────────────────────────────────
            // B. GASTOS FIJOS DEL MES
            // ────────────────────────────────────────────────────────────
            var paidThisMonthIds = paidFixedExpenses
                .Where(p => p.Year == m.Year && p.Month == m.Month)
                .Select(p => p.ExpenseID)
                .ToList();

            var fixedExpensesOfMonth = allFixedExpenses
                .Where(f => f.PaymentDay > 0
                         && f.PaymentDay <= daysInMonth
                         && !paidThisMonthIds.Contains(f.ID)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                         && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey))
                         && (f.PaymentYearMonth == null || f.PaymentYearMonth == monthKey))
                .ToList();

            foreach (var fe in fixedExpensesOfMonth)
            {
                decimal amountArs = fe.Currency == "USD" ? fe.Amount * cotizacionDolar : fe.Amount;

                // Metadatos TC para GastoFijo que representa el pago de una TC
                int? feTcAccountId = null;
                decimal? feTcMinimumAmount = null;
                decimal? feTcTotalAmount = null;
                string? feTcCurrency = null;
                if (fe.CreditCardAccountID.HasValue)
                {
                    var ccForFe = ccAccounts.FirstOrDefault(a => a.ID == fe.CreditCardAccountID.Value);
                    if (ccForFe != null)
                    {
                        feTcAccountId  = ccForFe.ID;
                        feTcCurrency   = ccForFe.Currency;
                        feTcMinimumAmount = ccForFe.EffectiveMinimumPayment.HasValue
                            ? (ccForFe.Currency == "USD" ? ccForFe.EffectiveMinimumPayment.Value * cotizacionDolar : ccForFe.EffectiveMinimumPayment.Value)
                            : null;
                        feTcTotalAmount = amountArs;
                        AddCreditCardScenario(
                            ccForFe,
                            amountArs,
                            fe.ID,
                            fe.StatementDueDate?.Day ?? fe.PaymentDay,
                            fe.Name.StartsWith("Saldo restante", StringComparison.OrdinalIgnoreCase),
                            fe.FinancedPrincipal,
                            fe.FinancingInterest,
                            fe.FinancingVat,
                            fe.FinancingStampTax,
                            fe.FinancingClosingDate?.Day);
                        continue;
                    }
                }

                var excludedDays = DistributionHelper.ParseExcludedDays(fe.ExcludedDays);
                var dist = DistributionHelper.Distribute(amountArs, fe.PaymentDay, fe.DistributionEndDay, excludedDays, daysInMonth)
                    .OrderBy(kv => kv.Key).ToList();

                foreach (var (kv, idx) in dist.Select((kv, idx) => (kv, idx)))
                {
                    var baseName = feTcCurrency != null
                        ? $"{fe.Name} ({feTcCurrency})"
                        : fe.Name;
                    var desc = dist.Count > 1 ? $"{baseName} (día {idx + 1}/{dist.Count})" : baseName;
                    AddItem(kv.Key, desc, kv.Value, false, "GastoFijo", (long)fe.ID,
                        tcAccountId: feTcAccountId, tcMinimumAmount: feTcMinimumAmount, tcTotalAmount: feTcTotalAmount);
                }

            }

            // ────────────────────────────────────────────────────────────
            // B2. INGRESOS FIJOS DEL MES
            // ────────────────────────────────────────────────────────────
            var receivedThisMonthIds = receivedFixedIncomes
                .Where(p => p.Year == m.Year && p.Month == m.Month)
                .Select(p => p.IncomeID)
                .ToList();

            var fixedIncomesOfMonth = allFixedIncomes
                .Where(f => f.ReceiptDay > 0
                         && f.ReceiptDay <= daysInMonth
                         && (f.PersonID == null || f.CollectionYearMonth == monthKey)
                         && (!receivedThisMonthIds.Contains(f.ID) || f.DistributionEndDay.HasValue)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                         && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey)))
                .ToList();

            foreach (var fi in fixedIncomesOfMonth)
            {
                decimal totalAmountArs = fi.Currency == "USD" ? fi.Amount * cotizacionDolar : fi.Amount;
                var receivedAmount = fi.ReceiptProgressYearMonth == monthKey ? fi.ReceivedAmount : 0m;
                decimal amountArs = Math.Max(0, totalAmountArs - receivedAmount);
                if (amountArs <= 0) continue;

                var receivedDays = fi.ReceiptProgressYearMonth == monthKey ? fi.ReceivedDays : null;
                var excludedDays = DistributionHelper.ParseExcludedDays(fi.ExcludedDays)
                    .Concat(DistributionHelper.ParseExcludedDays(receivedDays))
                    .Distinct()
                    .ToList();
                var dist = DistributionHelper.Distribute(amountArs, fi.ReceiptDay, fi.DistributionEndDay, excludedDays, daysInMonth)
                    .OrderBy(kv => kv.Key).ToList();

                foreach (var (kv, idx) in dist.Select((kv, idx) => (kv, idx)))
                {
                    var desc = dist.Count > 1 ? $"{fi.Name} (día {idx + 1}/{dist.Count})" : fi.Name;
                    AddItem(kv.Key, desc, kv.Value, true, "IngresoFijo", (long)fi.ID,
                        dist.Count > 1, isAutomaticPersonCollection: fi.PersonID.HasValue);
                }
            }

            // ────────────────────────────────────────────────────────────
            // C/D. TOTAL TC — saldo real para el próximo resumen y cuotas para los posteriores.
            // ────────────────────────────────────────────────────────────
            if (!hasCreditCardPayment && m > startDate)
            {
                foreach (var cc in ccAccounts)
                {
                    if (closedTcKeys.Contains($"{cc.ID}_{m.Year}-{m.Month:D2}")) continue;

                    // El primer mes futuro parte del saldo real de la cuenta TC,
                    // que ya contempla pagos parciales y consumos vigentes.
                    var immediateDueMonth = startDate.AddMonths(Math.Max(1, cc.DueMonthOffset ?? 1));
                    decimal total;
                    if (SameMonth(m, immediateDueMonth))
                    {
                        var pendingStatements = allFixedExpenses.Where(f =>
                                f.CreditCardAccountID == cc.ID && f.Amount > 0
                                && !f.RolledOverDate.HasValue
                                && string.CompareOrdinal(f.PaymentYearMonth, monthKey) < 0)
                            .ToList();
                        var nativeTotal = Math.Abs(cc.Balance);
                        decimal carriedPrincipal = 0m;
                        decimal financingInterest = 0m;
                        decimal financingVat = 0m;
                        decimal financingStampTax = 0m;
                        if (cc.Currency == "ARS")
                        {
                            var closingDate = new DateTime(
                                m.Year,
                                m.Month,
                                Math.Min(cc.ClosingDay ?? DateTime.DaysInMonth(m.Year, m.Month),
                                    DateTime.DaysInMonth(m.Year, m.Month)));
                            foreach (var statement in pendingStatements)
                            {
                                var calculation = CreditCardFinancingCalculator.Calculate(
                                    statement,
                                    closingDate,
                                    cc.CreditCardFinancingAnnualRate,
                                    creditCardStatementPayments
                                        .Where(p => p.FixedExpenseID == statement.ID)
                                        .Select(p => (p.Date, p.Amount)));
                                carriedPrincipal += calculation.CarriedPrincipal;
                                financingInterest += calculation.Interest;
                            }
                            financingVat = Math.Round(
                                financingInterest * cc.CreditCardFinancingVatRate / 100m, 2);
                            financingStampTax = Math.Round(
                                (nativeTotal + carriedPrincipal + financingInterest + financingVat)
                                * cc.CreditCardStampTaxRate / 100m, 2);
                        }
                        total = cc.Currency == "USD"
                            ? nativeTotal * cotizacionDolar
                            : nativeTotal + carriedPrincipal + financingInterest + financingVat + financingStampTax;

                        AddCreditCardScenario(
                            cc, total,
                            financedPrincipal: carriedPrincipal,
                            financingInterest: financingInterest,
                            financingVat: financingVat,
                            financingStampTax: financingStampTax);
                        continue;
                    }
                    else if (m > immediateDueMonth)
                    {
                        total = cardTransactions
                            .Where(t => t.AccountID == cc.ID)
                            .Sum(t => CreditCardProjectionHelper.GetAmountDueArs(t, m, startDate, cotizacionDolar));
                    }
                    else
                    {
                        continue;
                    }

                    AddCreditCardScenario(cc, total);
                }
            }

            // ────────────────────────────────────────────────────────────
            // E. COBROS DE PERSONAS
            // Lógica alineada con GetPersonAccountsHandler:
            //   - CC atribuidas: all-time (deuda acumulada permanente)
            //   - FE atribuidos: solo los activos en el mes m
            //   - Transacciones: solo las del mes m (gastos suman, cobros restan)
            // ────────────────────────────────────────────────────────────
            foreach (var person in personsWithCollection)
            {
                // Cuando el cierre ya congeló la cuenta como ingreso mensual,
                // ese snapshot reemplaza al cálculo dinámico del calendario.
                if (allFixedIncomes.Any(f => f.PersonID == person.ID
                                          && f.CollectionYearMonth == monthKey))
                    continue;

                // Respetar mes de inicio configurado
                if (!string.IsNullOrEmpty(person.CollectionFrom))
                {
                    var parts = person.CollectionFrom.Split('-');
                    if (parts.Length == 2
                        && int.TryParse(parts[0], out int fromYear)
                        && int.TryParse(parts[1], out int fromMonth)
                        && (m.Year < fromYear || (m.Year == fromYear && m.Month < fromMonth)))
                        continue;
                }

                var monthWasCollected = !string.IsNullOrEmpty(person.CollectedMonths)
                    && person.CollectedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey);
                var collectionCutoff = personAttributedTx
                    .Where(t => t.PersonID == person.ID
                             && t.Date < m.AddMonths(1)
                             && t.Category?.Type == "Ingreso"
                             && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase)
                             && !personCreditCardCollections.Any(c => c.PersonID == person.ID
                                                                   && Math.Abs((c.CreatedAt - t.Date).TotalSeconds) <= 5))
                    .Select(t => (DateTime?)t.Date)
                    .Max();

                // Compatibilidad con cobros antiguos que sólo marcaron el mes.
                if (monthWasCollected && !collectionCutoff.HasValue)
                    continue;

                // CC all-time
                decimal ccBalance = cardTransactions
                    .Where(cc => cc.SharedWith.Any(s => s.PersonID == person.ID)
                              && PersonCreditCardBalanceHelper.ShouldInclude(
                                  cc,
                                  m,
                                  collectionCutoff,
                                  personCreditCardCollections
                                      .Where(c => c.PersonID == person.ID && c.CreditCardTransactionID == cc.ID)
                                      .Select(c => c.CreatedAt)))
                    .Sum(cc => (cc.Account?.Currency == "USD" ? cc.Amount * cotizacionDolar : cc.Amount)
                             * (cc.SharedWith.FirstOrDefault(s => s.PersonID == person.ID)?.Percentage ?? 100m) / 100m);

                // FE del mes m
                decimal feBalance = allFixedExpenses
                    .Where(f => f.PersonID == person.ID
                             && (f.PaymentYearMonth == null || f.PaymentYearMonth == monthKey)
                             && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                             && (!collectionCutoff.HasValue || (f.StartDate.HasValue && f.StartDate.Value > collectionCutoff.Value))
                             && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey)))
                    .Sum(f => {
                        decimal amtArs = f.Currency == "USD" ? f.Amount * cotizacionDolar : f.Amount;
                        return amtArs * (f.PersonPercentage ?? 100m) / 100m;
                    });

                // Transacciones del mes m: gastos suman, cobros (ingresos) restan
                var monthPersonTx = personAttributedTx
                    .Where(t => t.PersonID == person.ID
                             && t.Date.Year == m.Year && t.Date.Month == m.Month
                             && (!collectionCutoff.HasValue || t.Date > collectionCutoff.Value));
                decimal txExpenses = monthPersonTx.Where(t => t.Category?.Type != "Ingreso")
                    .Sum(t => t.Amount * (t.PersonPercentage ?? 100m) / 100m);
                decimal txPayments = monthPersonTx.Where(t => t.Category?.Type == "Ingreso")
                    .Sum(t => t.Amount * (t.PersonPercentage ?? 100m) / 100m);

                decimal personBalance = ccBalance + feBalance + txExpenses - txPayments;
                var hasPriorFullCollection = personAttributedTx.Any(t =>
                    t.PersonID == person.ID
                    && t.Date < m
                    && t.Category?.Type == "Ingreso"
                    && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase));
                decimal netOwed = personBalance - (hasPriorFullCollection ? 0m : person.DiscountAmount ?? 0m);
                if (netOwed <= 0) continue;

                AddItem(person.CollectionDay!.Value, $"Cobro: {person.Name}", netOwed, true, "Personas", (long)person.ID);
            }

            // ────────────────────────────────────────────────────────────
            // TOTAL DEL MES Y ACUMULADO
            // ────────────────────────────────────────────────────────────
            if (m > startDate)
            {
                foreach (var setting in interestSettings)
                {
                    projectedInterestBalances.TryGetValue(setting.AccountID, out var projectedBalance);
                    var account = accounts.FirstOrDefault(a => a.ID == setting.AccountID);
                    if (account == null) continue;
                    projectedInterestDue.TryGetValue((setting.AccountID, m.Year, m.Month), out var dueCharges);
                    var hasGeneratedCharges = allFixedExpenses.Any(f =>
                        f.AccountID == setting.AccountID
                        && f.PaymentYearMonth == monthKey
                        && InterestExpenseHelper.IsAutomaticOverdraftCharge(f));
                    if (!hasGeneratedCharges)
                    {
                        if (dueCharges.Interest > 0)
                            AddItem(7, $"Intereses estimados - {account.Name}", dueCharges.Interest, false, "InteresEstimado");
                        if (dueCharges.Vat > 0)
                            AddItem(7, $"IVA estimado sobre intereses - {account.Name}", dueCharges.Vat, false, "InteresEstimado");
                        if (dueCharges.StampTax > 0)
                            AddItem(7, $"Sellos estimados por descubierto - {account.Name}", dueCharges.StampTax, false, "InteresEstimado");
                    }

                    decimal estimatedInterest = 0m;
                    decimal estimatedStampTax = 0m;

                    for (int day = 1; day <= daysInMonth; day++)
                    {
                        var fixedIncomeDelta = allFixedIncomes
                            .Where(f => f.AccountID == setting.AccountID
                                     && f.PersonID == null
                                     && f.ReceiptDay == day
                                     && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                                     && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(x => x.Trim()).Contains(monthKey)))
                            .Sum(f => f.Currency == "USD" ? f.Amount * cotizacionDolar : f.Amount);
                        var fixedExpenseDelta = allFixedExpenses
                            .Where(f => f.AccountID == setting.AccountID
                                     && f.PaymentDay == day
                                     && (f.PaymentYearMonth == null || f.PaymentYearMonth == monthKey)
                                     && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                                     && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(x => x.Trim()).Contains(monthKey)))
                            .Sum(f => f.Currency == "USD" ? f.Amount * cotizacionDolar : f.Amount);
                        var manualIncomeDelta = monthTrans
                            .Where(t => t.AccountID == setting.AccountID && t.DateTransaction!.Value.Day == day && t.Category.Type == "Ingreso")
                            .Sum(t => t.Currency == "USD" ? t.Amount * cotizacionDolar : t.Amount);
                        var manualExpenseDelta = monthTrans
                            .Where(t => t.AccountID == setting.AccountID && t.DateTransaction!.Value.Day == day && t.Category.Type != "Ingreso")
                            .Sum(t => t.Currency == "USD" ? t.Amount * cotizacionDolar : t.Amount);

                        var estimatedInterestPayment = day == 7
                            ? dueCharges.Interest + dueCharges.Vat + dueCharges.StampTax
                            : 0m;
                        projectedBalance += fixedIncomeDelta + manualIncomeDelta
                                          - fixedExpenseDelta - manualExpenseDelta - estimatedInterestPayment;

                        if (projectedBalance < 0)
                        {
                            // Misma fórmula que AccountInterestService: cada día se
                            // calcula una sola vez. Multiplicar por días consecutivos
                            // y volver a sumar producía crecimiento triangular.
                            estimatedInterest += Math.Round(
                                Math.Abs(projectedBalance) * setting.InterestRate / 365m, 2);
                            if (setting.ApplyStampTax)
                                estimatedStampTax += Math.Round(
                                    Math.Abs(projectedBalance) * setting.StampTaxAnnualRate / 365m, 2);
                        }
                    }

                    estimatedInterest = Math.Round(estimatedInterest, 2);
                    estimatedStampTax = Math.Round(estimatedStampTax, 2);
                    var estimatedVat = setting.ApplyVat
                        ? Math.Round(estimatedInterest * setting.VatRate, 2)
                        : 0m;
                    if (estimatedInterest > 0 || estimatedVat > 0 || estimatedStampTax > 0)
                    {
                        var nextMonth = m.AddMonths(1);
                        projectedInterestDue[(setting.AccountID, nextMonth.Year, nextMonth.Month)] =
                            (estimatedInterest, estimatedVat, estimatedStampTax);
                    }

                    projectedInterestBalances[setting.AccountID] = projectedBalance;
                }
            }

            decimal netoDelMes = itemsByDay.Values
                .SelectMany(items => items)
                .Sum(item => item.IsIncome ? item.Amount : -item.Amount);

            if (i == monthDiff)
            {
                if (viewingPast)
                {
                    // Mes anterior: solo días con ítems pendientes (sin cálculo de saldo).
                    foreach (var kvp in itemsByDay.OrderBy(kv => kv.Key))
                    {
                        var dayItems = kvp.Value.OrderBy(x => x.IsIncome ? 0 : 1).ToList();
                        result.Days.Add(new DailyBalanceDto
                        {
                            Day        = kvp.Key,
                            Date       = new DateTime(m.Year, m.Month, kvp.Key).ToString("yyyy-MM-dd"),
                            Income     = dayItems.Where(x => x.IsIncome).Sum(x => x.Amount),
                            Expense    = dayItems.Where(x => !x.IsIncome).Sum(x => x.Amount),
                            Balance    = 0,
                            BalanceFmt = "",
                            Items      = dayItems
                        });
                    }
                    result.HasPendingItems = result.Days.Count > 0;
                }
                else
                {
                    // Mes actual o futuro: saldo inicial + loop día a día
                    decimal startBal = viewingCurrent ? saldoMesInicio : acumulado;
                    result.StartingBalance    = startBal;
                    result.StartingBalanceFmt = startBal.ToString("C", culture);

                    decimal running = startBal;
                    var todayDate = fechaActual.Date;

                    for (int day = 1; day <= daysInMonth; day++)
                    {
                        List<DailyBalanceItemDto> items;

                        if (viewingCurrent && new DateTime(m.Year, m.Month, day).Date <= todayDate)
                        {
                            // Días pasados/hoy del mes actual: balance real + items proyectados no pagados
                            var dayTxs = actualMonthTxs.Where(t => t.Date.Day == day).ToList();
                            decimal inc = dayTxs.Where(t => t.Category?.Type == "Ingreso").Sum(t => t.Amount);
                            decimal exp = dayTxs.Where(t => t.Category?.Type != "Ingreso").Sum(t => t.Amount);
                            running += inc - exp;

                            var pastItems = itemsByDay.TryGetValue(day, out var pastProjList)
                                ? pastProjList.OrderBy(x => x.IsIncome ? 0 : 1).ToList()
                                : new List<DailyBalanceItemDto>();

                            decimal planInc = pastItems.Where(x => x.IsIncome).Sum(x => x.Amount);
                            decimal planExp = pastItems.Where(x => !x.IsIncome).Sum(x => x.Amount);
                            running += planInc - planExp;

                            result.Days.Add(new DailyBalanceDto
                            {
                                Day        = day,
                                Date       = new DateTime(m.Year, m.Month, day).ToString("yyyy-MM-dd"),
                                Income     = inc + planInc,
                                Expense    = exp + planExp,
                                Balance    = running,
                                BalanceFmt = running.ToString("C", culture),
                                Items      = pastItems
                            });
                            continue;
                        }

                        // Días futuros: proyecciones
                        items = itemsByDay.TryGetValue(day, out var projList)
                            ? projList.OrderBy(x => x.IsIncome ? 0 : 1).ToList()
                            : new List<DailyBalanceItemDto>();

                        decimal income  = items.Where(x => x.IsIncome).Sum(x => x.Amount);
                        decimal expense = items.Where(x => !x.IsIncome).Sum(x => x.Amount);
                        running += income - expense;

                        result.Days.Add(new DailyBalanceDto
                        {
                            Day        = day,
                            Date       = new DateTime(m.Year, m.Month, day).ToString("yyyy-MM-dd"),
                            Income     = income,
                            Expense    = expense,
                            Balance    = running,
                            BalanceFmt = running.ToString("C", culture),
                            Items      = items
                        });
                    }
                }
            }

            acumulado += netoDelMes;
        }

        return result;
    }

    private bool SameMonth(DateTime a, DateTime b) => a.Year == b.Year && a.Month == b.Month;
    private int MonthDiff(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + (to.Month - from.Month);

}
