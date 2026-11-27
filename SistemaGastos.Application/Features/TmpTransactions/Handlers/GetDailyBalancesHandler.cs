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
            .Include(t => t.Loan)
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
            .Include(f => f.Loan)
            .AsNoTracking()
            .Include(f => f.Category)
            .Include(f => f.Person)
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
            .Select(t => new { t.ID, ExpenseID = t.FixedExpenseID, Year = t.Date.Year, Month = t.Date.Month })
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
        var liquidAccounts = accounts.Where(a => a.Type != AccountType.TarjetaCredito).ToList();
        var defaultAccount = liquidAccounts.FirstOrDefault(a => a.Currency == "ARS"
            && a.Name.Contains("Santander", StringComparison.OrdinalIgnoreCase))
            ?? liquidAccounts.FirstOrDefault(a => a.Currency == "ARS");
        var referenceAccount = request.AccountId == 0 ? null
            : liquidAccounts.FirstOrDefault(a => a.ID == request.AccountId) ?? defaultAccount;
        decimal ToArs(decimal amount, string currency) => currency is "USD" or "USDT"
            ? amount * cotizacionDolar : amount;
        var projectedAccountBalances = liquidAccounts.ToDictionary(a => a.ID, a => ToArs(a.Balance, a.Currency));
        var currentRealTransactions = await context.Transaction.AsNoTracking().Include(t => t.Category)
            .Where(t => t.Account.UserID == request.UserID && t.Date >= new DateTime(fechaActual.Year, fechaActual.Month, 1)
                && t.Date <= fechaActual).ToListAsync(cancellationToken);
        var realInterestLogs = await context.AccountInterestDailyLog.AsNoTracking()
            .Where(l => l.UserID == request.UserID && l.Date >= (new DateTime(request.Year, request.Month, 1) < new DateTime(fechaActual.Year, fechaActual.Month, 1)
                    ? new DateTime(request.Year, request.Month, 1) : new DateTime(fechaActual.Year, fechaActual.Month, 1))
                && l.Date <= fechaActual).ToListAsync(cancellationToken);
        var projectedInterestDue = new Dictionary<(int AccountID, int Year, int Month),
            (decimal Interest, decimal Vat, decimal StampTax)>();

        var debtPlans = await context.PersonalDebtPlan.AsNoTracking()
            .Where(p => !p.Completed && context.PersonalDebt.Any(d => d.ID == p.PersonalDebtID && d.UserID == request.UserID && !d.Archived))
            .ToListAsync(cancellationToken);
        var debtNames = await context.PersonalDebt.AsNoTracking().Where(d => d.UserID == request.UserID)
            .ToDictionaryAsync(d => d.ID, d => d.Creditor, cancellationToken);

        if(request.DebtOverride is { } replacement) {
            if(!debtNames.ContainsKey(replacement.DebtID)
                || !liquidAccounts.Any(a=>a.ID==replacement.AccountID && a.Currency=="ARS"))
                throw new ArgumentException("La simulación de deuda no pertenece al usuario o a la cuenta indicada.");
            debtPlans.RemoveAll(p=>p.PersonalDebtID==replacement.DebtID);
            var virtualId=-1;
            debtPlans.AddRange(replacement.Plans.Select(p=>new Domain.Models.PersonalDebtPlan {
                ID=virtualId--,PersonalDebtID=replacement.DebtID,AccountID=replacement.AccountID,Date=p.Date.Date,Amount=p.Amount }));
        }

        (int? Id, string? Name, bool Assumed) ResolveFundingAccount(string source, long? id, int? cardId)
        {
            int? fundingId = source switch
            {
                "Planificado" => manualProjections.FirstOrDefault(x => x.ID == id)?.AccountID,
                "GastoFijo" => allFixedExpenses.FirstOrDefault(x => x.ID == id)?.AccountID,
                "IngresoFijo" => allFixedIncomes.FirstOrDefault(x => x.ID == id)?.AccountID,
                "InteresEstimado" => (int?)id,
                "Deuda" => debtPlans.FirstOrDefault(p => p.ID == id)?.AccountID,
                _ => null
            };
            if (cardId.HasValue)
                fundingId = allFixedExpenses.FirstOrDefault(x => x.ID == id)?.AccountID;
            var funding = liquidAccounts.FirstOrDefault(a => a.ID == fundingId);
            return funding != null ? (funding.ID, funding.DisplayName, false)
                : (defaultAccount?.ID, defaultAccount?.DisplayName, true);
        }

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
                    statement.StatementAnnualRate ?? account?.CreditCardFinancingAnnualRate ?? 0m,
                    creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID)
                        .Select(p => (p.Date, p.Amount)),account?.CreditCardConfiguration.UseComponentMinimum??false).Interest;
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
            IsPastMonth  = viewingPast,
            ReferenceAccountId = referenceAccount?.ID,
            ReferenceAccountName = referenceAccount?.DisplayName ?? "Consolidado (ARS)",
            Accounts = liquidAccounts.Select(a => new CalendarAccountDto { Id = a.ID, Name = a.DisplayName }).ToList()
        };

        // ====================================================================
        // 4. RECORRER MESES HASTA EL MES SOLICITADO, ACUMULANDO SALDO
        // ====================================================================
        int monthDiff = MonthDiff(startDate, requestedDate);
        int loopFrom  = viewingPast ? monthDiff : 0;
        var carriedPending = viewingPast ? new List<DailyBalanceItemDto>()
            : await OverdueProjectionHelper.LoadAsync(context, request.UserID, fechaActual.Date, cotizacionDolar, cancellationToken);

        decimal acumulado = viewingPast ? saldoMesInicio : saldoInicialTotal;
        var projectedCardStates = new Dictionary<int, CreditCardProjectionHelper.StatementState>();
        foreach (var cc in ccAccounts)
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

        for (int i = loopFrom; i <= monthDiff; i++)
        {
            var m = startDate.AddMonths(i);
            var daysInMonth = DateTime.DaysInMonth(m.Year, m.Month);
            var monthKey = $"{m.Year}-{m.Month:D2}";
            var itemsByDay = new Dictionary<int, List<DailyBalanceItemDto>>();
            var overdueByDay = new Dictionary<int, List<DailyBalanceItemDto>>();
            void PreserveOverdueItems() {
                foreach(var expiredDay in itemsByDay.Keys.Where(day=>m.AddDays(day-1).Date<fechaActual.Date).ToList()) {
                    // Preserve the original date for tracking; these are not actual cash movements.
                    foreach(var item in itemsByDay[expiredDay].Where(item => !scheduleOverrides.Any(o =>
                        o.YearMonth == monthKey && (o.SourceType == "Omitido:" + item.SourceType || o.SourceType == "Gestionado:" + item.SourceType)
                        && o.SourceID == item.SourceId && o.OriginalDay == expiredDay))) {
                        item.IsOverdue=true;
                        if(!overdueByDay.TryGetValue(expiredDay,out var rows))overdueByDay[expiredDay]=rows=new();
                        rows.Add(item);
                    }
                    itemsByDay.Remove(expiredDay);
                }
            }
            if (m > startDate)
                await CreditCardUsdPesificationHelper.ConvertProjectedRemaindersAsync(
                    ccAccounts, projectedCardStates, dolarService, fechaActual, cotizacionDolar);
            var statementsThisMonth = new Dictionary<int, Domain.Models.FixedExpense>();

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

                var funding = ResolveFundingAccount(sourceType, sourceId, tcAccountId);
                list.Add(new DailyBalanceItemDto
                {
                    SourceId = sourceId,
                    FundingAccountId = funding.Id,
                    FundingAccountName = funding.Name,
                    FundingAccountAssumed = funding.Assumed,
                    Description = description,
                    Amount = amount,
                    AmountFmt = amount.ToString("C", culture),
                    IsIncome = isIncome,
                    SourceType = sourceType,
                    Day = day,
                    IsDistributed = isDistributed,
                    TcAutomaticMinimumProjection = tcAccountId.HasValue && MonthDiff(startDate,m)>=2,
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
                    TcStatementOriginalTotal = tcTotalAmount.HasValue
                        ? tcTotalAmount + (tcPaidAmount ?? 0) : null,
                    TcStatementPurchases = tcTotalAmount.HasValue
                        ? Math.Max(0, tcTotalAmount.Value + (tcPaidAmount ?? 0)
                            - (tcFinancedPrincipal ?? 0) - (tcFinancingInterest ?? 0)
                            - (tcFinancingVat ?? 0) - (tcFinancingStampTax ?? 0)) : null,
                    TcAccruedInterest = tcAccountId.HasValue
                        ? GetAccruedInterest(tcAccountId.Value, monthKey)
                        : null,
                    TcIsRemainingBalance = tcIsRemainingBalance,
                    CanReschedule = canReschedule,
                    ScheduleSourceType = canReschedule ? scheduleSourceType : null,
                    ScheduleSourceId = canReschedule ? scheduleSourceId : null,
                    ScheduleOriginalDay = originalDay
                });
                if (tcAccountId.HasValue && statementsThisMonth.TryGetValue(tcAccountId.Value, out var detailStatement))
                {
                    var card = ccAccounts.Single(a => a.ID == tcAccountId.Value);
                    var previousStatement = allFixedExpenses.Where(f => f.CreditCardAccountID == card.ID
                        && f.PaymentYearMonth != null && string.CompareOrdinal(f.PaymentYearMonth, monthKey) < 0)
                        .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
                    if (projectedCardStates.TryGetValue(card.ID, out var priorState)
                        && string.CompareOrdinal(priorState.Statement.PaymentYearMonth, monthKey) < 0)
                        previousStatement = priorState.Statement;
                    var paid = creditCardStatementPayments.Where(p => p.FixedExpenseID == detailStatement.ID).Sum(p => p.Amount);
                    var detail = CreditCardStatementDetailHelper.Build(card, detailStatement, paid,
                        cardTransactions.Where(t => t.AccountID == card.ID).Sum(t => t.Amount), previousStatement);
                    var saved = allFixedExpenses.FirstOrDefault(f => f.ID == detailStatement.ID);
                    detail.IsProjection = detailStatement.ID == 0 || saved != null && !ReferenceEquals(saved, detailStatement);
                    detail.SavedRemaining = saved?.Amount;
                    var added = list.Last();
                    var rate = card.Currency == "USD" ? cotizacionDolar : 1m;
                    added.TcStatementDetail = detail;
                    added.TcStatementPurchases = detail.Purchases * rate;
                    added.TcStatementOriginalTotal = detail.GrossTotal * rate;
                    added.TcPaidAmount = detail.Payments * rate;
                }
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
                int? frozenClosingDay = null,
                bool consolidatedClosing = false)
            {
                if (totalArs <= 0) return;

                var paidAmountArs = fixedExpenseId.HasValue
                    ? creditCardStatementPayments
                        .Where(p => p.FixedExpenseID == fixedExpenseId.Value)
                        .Sum(p => p.Amount)
                    : 0m;

                var scenario = tcScenarios.FirstOrDefault(x => x.AccountID == cc.ID && x.YearMonth == monthKey);
                var (mode,distributionStrategy)=CreditCardProjectionHelper.CalendarPolicy(cc,m,fechaActual,scenario);
                var nativeRemaining = new Domain.Models.FixedExpense { Amount = totalArs / (cc.Currency == "USD" ? cotizacionDolar : 1m),
                    StatementMinimumPayment = statementsThisMonth.GetValueOrDefault(cc.ID)?.StatementMinimumPayment };
                var minimumArs = CreditCardProjectionHelper.GetPendingPaymentArs(cc, nativeRemaining,
                    TcProjectionMode.Minimo, null, cotizacionDolar, paidAmountArs);
                var accountCustomArs = cc.TcCustomPaymentAmount.HasValue
                    ? cc.TcCustomPaymentAmount.Value * (cc.Currency == "USD" ? cotizacionDolar : 1m)
                    : (decimal?)null;
                var customArs = scenario?.CustomAmount ?? accountCustomArs;
                var selectedPaymentArs = CreditCardProjectionHelper.GetPendingPaymentArs(cc, nativeRemaining,
                    mode, customArs, cotizacionDolar, paidAmountArs);
                if (selectedPaymentArs <= 0) return;
                // Generated statements keep the due date captured at closing.
                var dueDay = Math.Clamp(frozenDueDay ?? cc.DueDay ?? FallbackDueDay, 1, daysInMonth);
                var isCurrentMonth = m.Year == fechaActual.Year && m.Month == fechaActual.Month;
                var overdueWithoutPayment = isCurrentMonth && fechaActual.Day > dueDay;
                var closingDay = Math.Clamp(frozenClosingDay ?? cc.ClosingDay ?? daysInMonth, 1, daysInMonth);

                if (distributionStrategy is TcDistributionStrategy.LumpSumBeforeDueDate
                    or TcDistributionStrategy.LumpSumBeforeClosingDate
                    or TcDistributionStrategy.LumpSumOnClosingDate)
                {
                    var usesClosingDate = distributionStrategy is
                        TcDistributionStrategy.LumpSumBeforeClosingDate or
                        TcDistributionStrategy.LumpSumOnClosingDate;
                    var referenceDay = usesClosingDate ? closingDay : dueDay;
                    var targetDay = distributionStrategy == TcDistributionStrategy.LumpSumOnClosingDate
                        ? referenceDay
                        : Math.Max(1, referenceDay - 1);
                    if (consolidatedClosing && usesClosingDate) targetDay = dueDay;
                    var timingLabel = consolidatedClosing && usesClosingDate ? "al vencimiento" : distributionStrategy switch
                    {
                        TcDistributionStrategy.LumpSumBeforeClosingDate => "antes del cierre",
                        TcDistributionStrategy.LumpSumOnClosingDate => "el día del cierre",
                        _ => "antes del vencimiento"
                    };
                    var paymentLabel = mode == TcProjectionMode.Personalizado
                        ? $"Pago personalizado TC {timingLabel}"
                        : mode == TcProjectionMode.Minimo
                            ? $"Mínimo TC {timingLabel}"
                            : $"Saldo TC {timingLabel}";
                    if (isCurrentMonth) targetDay = Math.Max(targetDay, fechaActual.Day);
                    AddItem(targetDay, $"{paymentLabel} - {cc.Name} ({(cc.Currency == "USD" ? "equivalente en ARS" : cc.Currency)})", selectedPaymentArs, false,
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
                if (consolidatedClosing) distributionEnd = distributionStart;
                var distributed = DistributionHelper.Distribute(
                    selectedPaymentArs, distributionStart, distributionEnd, excludedDays, daysInMonth);
                foreach (var (day, amount) in distributed)
                    AddItem(day, $"{label} - {cc.Name} ({(cc.Currency == "USD" ? "equivalente en ARS" : cc.Currency)})", amount, false,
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
            if (m == startDate && !viewingPast && carriedPending.Count > 0)
                itemsByDay[fechaActual.Day] = new List<DailyBalanceItemDto>(carriedPending);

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
                    var desc = t.Loan != null ? $"{t.Description} · cuota {t.LoanInstallmentNumber}/{t.Loan.TotalInstallments}" : isDistributed ? $"{t.Description} (día {idx + 1}/{dist.Count})" : t.Description;
                    AddItem(kv.Key, desc, dayAmount, isIncome, "Planificado", t.ID, isDistributed);
                    if (t.Loan != null)
                    {
                        var added = itemsByDay[kv.Key].Last();
                        added.Loan = LoanProjectionHelper.Summary(t.Loan);
                        added.LoanInstallmentNumber = t.LoanInstallmentNumber;
                    }
                }
            }

            bool hasCreditCardPayment = monthTrans.Any(t =>
                t.Category.Type == "Gasto"
                && !string.IsNullOrEmpty(t.Description)
                && t.Description.Contains("Total TC", StringComparison.OrdinalIgnoreCase));

            foreach (var plan in debtPlans.Where(p => p.Date.Year == m.Year && p.Date.Month == m.Month))
                AddItem(plan.Date.Day, $"Devolución a {debtNames[plan.PersonalDebtID]}", plan.Amount, false, "Deuda", plan.ID);

            // ────────────────────────────────────────────────────────────
            // B. GASTOS FIJOS DEL MES
            // ────────────────────────────────────────────────────────────
            var paidThisMonthIds = paidFixedExpenses
                .Where(p => p.Year == m.Year && p.Month == m.Month)
                .Select(p => p.ExpenseID)
                .ToList();

            var fixedExpensesOfMonth = allFixedExpenses
                .Where(f => f.PaymentDay > 0
                         && (!f.CreditCardAccountID.HasValue || ((!f.RolledOverDate.HasValue || string.CompareOrdinal(f.PaymentYearMonth, startDate.ToString("yyyy-MM")) >= 0) && f.Amount > 0))
                         && !paidThisMonthIds.Contains(f.ID)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                         && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey))
                         && (f.PaymentYearMonth == null || f.PaymentYearMonth == monthKey)
                         && (f.LoanID == null || LoanProjectionHelper.InstallmentForMonth(f, m.Year, m.Month).HasValue)
                         && !(m > startDate && InterestExpenseHelper.IsLiveAccrual(f, fechaActual.Date)))
                .ToList();

            foreach (var fe in fixedExpensesOfMonth)
            {
                var monthlyAmount = MonthlyProjectionHelper.Amount(scheduleOverrides.Where(o => o.YearMonth == monthKey), "GastoFijo", fe.ID, fe.Amount);
                if (fe.Loan != null)
                {
                    var ordinal = LoanProjectionHelper.InstallmentForMonth(fe, m.Year, m.Month);
                    var dueDay = Math.Min(fe.PaymentDay, daysInMonth);
                    AddItem(dueDay, $"{fe.Name} · cuota {ordinal}/{fe.Loan.TotalInstallments}", ToArs(monthlyAmount, fe.Currency), false, "GastoFijo", fe.ID);
                    // AddItem puede reprogramar el día; localizar la fila por su origen.
                    var row = itemsByDay.Values.SelectMany(x => x).Last(x => x.SourceType == "GastoFijo" && x.SourceId == fe.ID);
                    row.Loan = LoanProjectionHelper.Summary(fe.Loan); row.LoanInstallmentNumber = ordinal;
                    continue;
                }
                decimal amountArs = fe.Currency == "USD" ? monthlyAmount * cotizacionDolar : monthlyAmount;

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
                        var currencyRate = ccForFe.Currency == "USD" ? cotizacionDolar : 1m;
                        var statement = fe;
                        if (m > startDate && projectedCardStates.TryGetValue(ccForFe.ID, out var projectedPrevious))
                            statement = CreditCardProjectionHelper.ReprojectExistingStatement(ccForFe, fe, m,
                                projectedPrevious, creditCardStatementPayments.Where(p => p.FixedExpenseID == fe.ID)
                                    .Sum(p => p.Amount) / currencyRate);
                        statementsThisMonth[ccForFe.ID] = statement;
                        amountArs = statement.Amount * currencyRate;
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
                            statement.FinancedPrincipal * currencyRate,
                            statement.FinancingInterest * currencyRate,
                            statement.FinancingVat * currencyRate,
                            statement.FinancingStampTax * currencyRate,
                            fe.FinancingClosingDate?.Day,
                            fe.StatementClosingDate.HasValue);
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
                .Where(f => !f.PersonID.HasValue && f.ReceiptDay > 0
                         && (f.CollectionYearMonth == null || f.CollectionYearMonth == monthKey)
                         && (!receivedThisMonthIds.Contains(f.ID) || f.DistributionEndDay.HasValue)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= m)
                         && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(monthKey)))
                .ToList();

            foreach (var fi in fixedIncomesOfMonth)
            {
                var monthlyAmount = MonthlyProjectionHelper.Amount(scheduleOverrides.Where(o => o.YearMonth == monthKey), "IngresoFijo", fi.ID, fi.Amount);
                decimal totalAmountArs = fi.Currency == "USD" ? monthlyAmount * cotizacionDolar : monthlyAmount;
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

                    var immediateDueMonth = startDate.AddMonths(Math.Max(1, cc.DueMonthOffset ?? 1));
                    if (m < immediateDueMonth) continue;
                    var purchases = cardTransactions.Where(t => t.AccountID == cc.ID)
                        .Sum(t => CreditCardProjectionHelper.GetAmountDueArs(t, m, startDate, 1m));
                    projectedCardStates.TryGetValue(cc.ID, out var previous);
                    var projected = CreditCardProjectionHelper.ProjectNextStatement(cc, m, purchases, previous,
                        purchaseBuckets: CreditCardMinimumHelper.Classify(cardTransactions.Where(t=>t.AccountID==cc.ID),m,startDate),
                        additionalCharges: CreditCardMinimumHelper.EstimateUsdCharges(cc,cardTransactions,m,startDate,cotizacionDolar));
                    statementsThisMonth[cc.ID] = projected;
                    var currencyRate = cc.Currency == "USD" ? cotizacionDolar : 1m;
                    AddCreditCardScenario(cc, projected.Amount * currencyRate,
                        financedPrincipal: projected.FinancedPrincipal * currencyRate,
                        financingInterest: projected.FinancingInterest * currencyRate,
                        financingVat: projected.FinancingVat * currencyRate,
                        financingStampTax: projected.FinancingStampTax * currencyRate);
                }
            }

            // ────────────────────────────────────────────────────────────
            // E. COBROS DE PERSONAS
            // Lógica alineada con GetPersonAccountsHandler:
            //   - CC atribuidas: all-time (deuda acumulada permanente)
            //   - FE atribuidos: solo los activos en el mes m
            //   - Transacciones: solo las del mes m (gastos suman, cobros restan)
            // ────────────────────────────────────────────────────────────
            // Expired projections remain visible without treating them as payments already made.
            PreserveOverdueItems();

            foreach (var (accountId, statement) in statementsThisMonth)
            {
                var cc = ccAccounts.First(a => a.ID == accountId);
                var rate = cc.Currency == "USD" ? cotizacionDolar : 1m;
                var planned = itemsByDay.Values.Concat(overdueByDay.Values).SelectMany(items => items)
                    .Where(item => item.TcAccountId == accountId && !item.IsIncome)
                    .Select(item => (Date: m.AddDays(item.Day - 1) < fechaActual.Date
                        ? fechaActual.Date : m.AddDays(item.Day - 1), Amount: item.Amount / rate));
                var actual = creditCardStatementPayments.Where(p => p.FixedExpenseID == statement.ID)
                    .Select(p => (p.Date, p.Amount / rate));
                projectedCardStates[accountId] = CreditCardProjectionHelper.ApplyPlannedPayments(statement, actual, planned);
            }

            var personAccounts = await new SistemaGastos.Application.Features.Persons.Handlers.GetPersonAccountsHandler(context, dolarService)
                .Handle(new SistemaGastos.Application.Features.Persons.Queries.GetPersonAccountsQuery(
                    request.UserID, m.Year, m.Month, ReferenceIsCollectionMonth: true), cancellationToken);
            foreach (var person in personAccounts.Where(p => p.CollectionDay.HasValue && p.NetOwed > 0))
            {
                if (!string.IsNullOrEmpty(person.CollectionFrom)
                    && string.CompareOrdinal(person.CollectionFrom, monthKey) > 0)
                    continue;
                AddItem(person.CollectionDay!.Value, $"Cuenta de {person.PersonName}", person.NetOwed,
                    true, "Personas", (long)person.PersonID);
            }

            // ────────────────────────────────────────────────────────────
            // TOTAL DEL MES Y ACUMULADO
            // ────────────────────────────────────────────────────────────
            // Una única fuente: los ítems ya distribuidos y reprogramados del calendario.
            var budgets = await new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetTabHandler(context, dolarService)
                .Handle(new SistemaGastos.Application.Features.Budgets.Queries.GetBudgetTabQuery(request.UserID, m.Month, m.Year), cancellationToken);
            foreach (var budget in budgets.Where(b => b.DistributionMode != "None"))
            {
                // Los gastos reales ya reducen Remaining. Los pendientes de esta
                // categoría también reservan dinero: no volver a presupuestarlos.
                var committed = itemsByDay.Values.Concat(overdueByDay.Values).SelectMany(x => x).Where(item => !item.IsIncome && !item.TcAccountId.HasValue
                    && ((item.SourceType == "Planificado" && manualProjections.Any(t => t.ID == item.SourceId && t.CategoryID == budget.CategoryId))
                        || (item.SourceType == "GastoFijo" && allFixedExpenses.Any(f => f.ID == item.SourceId && f.CategoryID == budget.CategoryId))))
                    .Sum(item => item.Amount);
                var distribution = BudgetDistributionHelper.Distribute(Math.Max(0m, budget.Remaining - committed),
                    budget.DistributionMode, budget.DistributionDays, m.Year, m.Month, fechaActual);
                foreach (var allocation in distribution.Where(x => x.Value > 0))
                {
                    AddItem(allocation.Key, $"Presupuesto previsto - {budget.CategoryName}", allocation.Value, false, "Presupuesto", budget.ID);
                    var item = itemsByDay[allocation.Key].Last();
                    item.BudgetLimit = budget.Limit;
                    item.BudgetSpent = budget.Spent;
                    item.BudgetRemaining = budget.Remaining;
                    item.BudgetCommitted = committed;
                    item.BudgetPercentage = budget.PercentageVisual;
                }
            }

            PreserveOverdueItems();

            var accountSnapshots = new Dictionary<int, List<CalendarAccountBalanceDto>>();
            decimal referenceOpeningBalance = 0m;
            {
                if (m == startDate || viewingPast)
                {
                    foreach (var tx in (viewingPast ? allTxsFromViewed.Where(t => t.Date <= fechaActual) : currentRealTransactions))
                        if (projectedAccountBalances.ContainsKey(tx.AccountID))
                            projectedAccountBalances[tx.AccountID] -= (tx.Category?.Type == "Ingreso" ? 1m : -1m)
                                * ToArs(tx.Amount, liquidAccounts.First(a => a.ID == tx.AccountID).Currency);
                }
                foreach (var setting in interestSettings)
                {
                    var account = liquidAccounts.FirstOrDefault(a => a.ID == setting.AccountID);
                    if (account == null || m <= startDate) continue;
                    projectedInterestDue.TryGetValue((setting.AccountID, m.Year, m.Month), out var due);
                    if (!fixedExpensesOfMonth.Any(f => f.AccountID == setting.AccountID
                        && f.PaymentYearMonth == monthKey && InterestExpenseHelper.IsAutomaticOverdraftCharge(f)))
                    {
                        AddItem(7, $"Intereses estimados de {m.AddMonths(-1).ToString("MMMM yyyy", culture)} - {account.Name}", due.Interest, false, "InteresEstimado", account.ID);
                        AddItem(7, $"IVA estimado sobre intereses de {m.AddMonths(-1).ToString("MMMM yyyy", culture)} - {account.Name}", due.Vat, false, "InteresEstimado", account.ID);
                        AddItem(7, $"Sellos estimados por descubierto de {m.AddMonths(-1).ToString("MMMM yyyy", culture)} - {account.Name}", due.StampTax, false, "InteresEstimado", account.ID);
                    }
                }
                referenceOpeningBalance = projectedAccountBalances.Where(a => referenceAccount == null || a.Key == referenceAccount.ID).Sum(a => a.Value);
                var monthlyInterest = liquidAccounts.ToDictionary(a => a.ID, _ => 0m);
                var monthlyStamp = liquidAccounts.ToDictionary(a => a.ID, _ => 0m);
                for (int day = 1; day <= daysInMonth; day++)
                {
                    var date = new DateTime(m.Year, m.Month, day);
                    var isReal = date.Date <= fechaActual.Date;
                    if (m <= startDate && isReal)
                    {
                        foreach (var tx in (viewingPast ? actualMonthTxs : currentRealTransactions).Where(t => t.Date.Day == day))
                            if (projectedAccountBalances.ContainsKey(tx.AccountID))
                                projectedAccountBalances[tx.AccountID] += (tx.Category?.Type == "Ingreso" ? 1m : -1m)
                                    * ToArs(tx.Amount, liquidAccounts.First(a => a.ID == tx.AccountID).Currency);
                        if (!viewingPast && date.Date == fechaActual.Date)
                            foreach (var item in itemsByDay.Where(k => k.Key <= day).SelectMany(k => k.Value).Concat(overdueByDay.Values.SelectMany(x=>x)))
                                if (item.FundingAccountId.HasValue && projectedAccountBalances.ContainsKey(item.FundingAccountId.Value))
                                    projectedAccountBalances[item.FundingAccountId.Value] += item.IsIncome ? item.Amount : -item.Amount;
                    }
                    else
                    {
                        var planned = itemsByDay.GetValueOrDefault(day) ?? new List<DailyBalanceItemDto>();
                        foreach (var item in planned)
                            if (item.FundingAccountId.HasValue && projectedAccountBalances.ContainsKey(item.FundingAccountId.Value))
                                projectedAccountBalances[item.FundingAccountId.Value] += item.IsIncome ? item.Amount : -item.Amount;
                    }
                    var snapshots = new List<CalendarAccountBalanceDto>();
                    foreach (var account in liquidAccounts)
                    {
                        var setting = interestSettings.FirstOrDefault(x => x.AccountID == account.ID);
                        var balance = projectedAccountBalances[account.ID];
                        // Cada contador nace en cero el día 1. Saldo bancario sí continúa entre meses.
                        var realLog = realInterestLogs.FirstOrDefault(l => l.AccountID == account.ID && l.Date.Date == date.Date);
                        var estimated = date.Date >= fechaActual.Date;
                        var accrualBalance = !estimated && realLog != null ? ToArs(realLog.Balance, account.Currency) : balance;
                        decimal dailyInterest = 0m;
                        if (setting != null && date.Date >= setting.CreatedAt.Date)
                        {
                            // La base se limita en la moneda de la cuenta antes de convertir a ARS.
                            var currencyRate = ToArs(1m, account.Currency);
                            var nativeBalance = accrualBalance / currencyRate;
                            dailyInterest = !estimated && realLog != null
                                ? ToArs(setting.LimitRecordedDailyInterest(nativeBalance, realLog.DailyInterest, account.Currency), account.Currency)
                                : ToArs(setting.CalculateDailyInterest(nativeBalance, account.Currency), account.Currency);
                            monthlyInterest[account.ID] += dailyInterest;
                            if (setting.ApplyStampTax && accrualBalance < 0)
                                monthlyStamp[account.ID] += ToArs(setting.GetChargeableOverdraft(nativeBalance, account.Currency), account.Currency) * setting.StampTaxAnnualRate / 365m;
                        }
                        var interest = monthlyInterest[account.ID];
                        var stamp = Math.Round(monthlyStamp[account.ID], 2);
                        var thresholdArs = account.BalanceWarningThreshold.HasValue
                            ? ToArs(account.BalanceWarningThreshold.Value, account.Currency) : (decimal?)null;
                        snapshots.Add(new CalendarAccountBalanceDto {
                            AccountId = account.ID, AccountName = account.DisplayName, Balance = balance,
                            IsEstimated = estimated, InterestIsEstimated = estimated,
                            BalanceWarningThreshold = thresholdArs,
                            HasBalanceWarning = thresholdArs.HasValue && balance <= thresholdArs.Value,
                            DailyInterest = dailyInterest, AccruedInterest = interest, Vat = setting?.ApplyVat == true ? Math.Round(interest * setting.VatRate, 2) : 0m,
                            StampTax = Math.Round(stamp, 2)
                        });
                    }
                    accountSnapshots[day] = snapshots;
                }
                foreach (var snapshot in accountSnapshots[daysInMonth])
                {
                    var nextMonth = m.AddMonths(1);
                    projectedInterestDue[(snapshot.AccountId, nextMonth.Year, nextMonth.Month)] =
                        (snapshot.AccruedInterest, snapshot.Vat, snapshot.StampTax);
                }
            }

            decimal netoDelMes = itemsByDay.Values.Concat(overdueByDay.Values)
                .SelectMany(items => items)
                .Sum(item => item.IsIncome ? item.Amount : -item.Amount);

            if (i == monthDiff)
            {
                if (viewingPast)
                {
                    // Mes histórico: saldos/devengos reales de todos los días y pendientes visibles.
                    for (var day = 1; day <= daysInMonth; day++)
                    {
                        var dayItems = itemsByDay.GetValueOrDefault(day, []).OrderBy(x => x.IsIncome ? 0 : 1).ToList();
                        result.Days.Add(new DailyBalanceDto
                        {
                            Day = day, Date = new DateTime(m.Year, m.Month, day).ToString("yyyy-MM-dd"),
                            Income = dayItems.Where(x => x.IsIncome).Sum(x => x.Amount),
                            Expense = dayItems.Where(x => !x.IsIncome).Sum(x => x.Amount), Items = dayItems
                        });
                    }
                    result.HasPendingItems = result.Days.Any(d => d.Items.Count > 0);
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

            if (i == monthDiff)
            {
                result.StartingBalance = referenceOpeningBalance;
                result.StartingBalanceFmt = referenceOpeningBalance.ToString("C", culture);
                result.MonthlyInterest = accountSnapshots[daysInMonth]
                    .Where(a => interestSettings.Any(s => s.AccountID == a.AccountId)
                        && (referenceAccount == null || a.AccountId == referenceAccount.ID))
                    .Select(a => new CalendarMonthlyInterestDto {
                        AccountId = a.AccountId, AccountName = a.AccountName,
                        PeriodStart = m.ToString("yyyy-MM-dd"),
                        PeriodEnd = m.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd"),
                        IsEstimated = m.AddMonths(1).AddDays(-1) >= fechaActual.Date,
                        Interest = accountSnapshots.Values.Sum(days => days.Single(x => x.AccountId == a.AccountId).DailyInterest),
                        Vat = a.Vat, StampTax = a.StampTax
                    }).ToList();
                foreach (var day in result.Days)
                {
                    if(overdueByDay.TryGetValue(day.Day,out var overdue))day.Items.AddRange(overdue);
                    var recorded=actualMonthTxs.Where(t=>t.Date.Date<=fechaActual.Date && t.Date.Day==day.Day
                        && liquidAccounts.Any(a=>a.ID==t.AccountID)).ToList();
                    foreach(var tx in recorded) {
                        var account=liquidAccounts.Single(a=>a.ID==tx.AccountID);
                        var amount=ToArs(tx.Amount,account.Currency);
                        day.Items.Add(new DailyBalanceItemDto {SourceType="Transaccion",SourceId=tx.ID,Day=day.Day,
                            Description=tx.Description,Amount=amount,AmountFmt=amount.ToString("C",culture),
                            IsIncome=tx.Category?.Type=="Ingreso",IsRecorded=true,CanReschedule=false,
                            FundingAccountId=account.ID,FundingAccountName=account.DisplayName});
                    }
                    if(DateTime.ParseExact(day.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture).Date<fechaActual.Date) {
                        day.Income=recorded.Where(t=>t.Category?.Type=="Ingreso").Sum(t=>ToArs(t.Amount,liquidAccounts.Single(a=>a.ID==t.AccountID).Currency));
                        day.Expense=recorded.Where(t=>t.Category?.Type!="Ingreso").Sum(t=>ToArs(t.Amount,liquidAccounts.Single(a=>a.ID==t.AccountID).Currency));
                    }
                    day.AccountBalances = accountSnapshots[day.Day];
                    day.Balance = day.AccountBalances.Where(a => referenceAccount == null || a.AccountId == referenceAccount.ID)
                        .Sum(a => a.Balance);
                    day.BalanceFmt = day.Balance.ToString("C", culture);
                    day.HasBalanceWarning = day.AccountBalances.Any(a => a.HasBalanceWarning
                        && (referenceAccount == null || a.AccountId == referenceAccount.ID));
                }
            }
            acumulado += netoDelMes;
        }

        var dismissed = scheduleOverrides.Where(o => o.YearMonth == $"{request.Year:D4}-{request.Month:D2}"
            && o.SourceType.StartsWith("Omitido:")).ToList();
        foreach(var day in result.Days) {
            if (DateTime.ParseExact(day.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture).Date < fechaActual.Date)
                day.Items.RemoveAll(item => !item.IsRecorded && dismissed.Any(o => o.OriginalDay == day.Day
                    && o.SourceID == item.SourceId && (o.SourceType == "Omitido:" + item.SourceType || o.SourceType == "Gestionado:" + item.SourceType)));
            if(DateTime.ParseExact(day.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture).Date<fechaActual.Date)
                foreach(var item in day.Items.Where(i=>!i.IsRecorded))item.IsOverdue=true;
            day.Items=CreditCardCalendarGroupHelper.Group(day.Items,ccAccounts,cotizacionDolar);
        }
        result.HasPendingItems=result.Days.Any(day=>day.Items.Any(item=>!item.IsRecorded));
        return result;
    }

    private bool SameMonth(DateTime a, DateTime b) => a.Year == b.Year && a.Month == b.Month;
    private int MonthDiff(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + (to.Month - from.Month);

}
