using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class SyncCreditCardFixedExpensesHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<SyncCreditCardFixedExpensesCommand, int>
{
    public async Task<int> Handle(SyncCreditCardFixedExpensesCommand request, CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        var closingMonth = new DateTime(request.Year, request.Month, 1);

        if (request.Year != today.Year || request.Month != today.Month)
            return 0;

        var ccAccounts = await context.Account
            .Where(a => a.UserID == request.UserID && a.Type == AccountType.TarjetaCredito)
            .ToListAsync(cancellationToken);

        if (ccAccounts.Count == 0) return 0;

        // ARS y USD representan el mismo resumen. La configuración operativa
        // se toma de la cuenta configurada del grupo y se replica en memoria
        // para que ambas monedas cierren en el mismo ciclo.
        foreach (var group in ccAccounts.GroupBy(CreditCardAccountGroupHelper.GetKey))
        {
            var schedule = group
                .OrderByDescending(a => a.ClosingDay.HasValue)
                .ThenByDescending(a => a.Currency.Equals("ARS", StringComparison.OrdinalIgnoreCase))
                .First();
            if (!schedule.ClosingDay.HasValue) continue;

            foreach (var account in group)
            {
                account.ClosingDay = schedule.ClosingDay;
                account.DueDay = schedule.DueDay;
                account.DueMonthOffset = schedule.DueMonthOffset;
            }
        }

        var cycleTransactions = await context.CreditCardTransaction.AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID).ToListAsync(cancellationToken);
        var currentCardTotals = ccAccounts.ToDictionary(a => a.ID, a => cycleTransactions
            .Where(t => t.AccountID == a.ID && t.TransactionDate.Date <= closingMonth.AddDays(
                Math.Clamp(a.ClosingDay ?? DateTime.DaysInMonth(closingMonth.Year, closingMonth.Month),
                    1, DateTime.DaysInMonth(closingMonth.Year, closingMonth.Month)) - 1).Date)
            .Sum(t => t.Amount));

        // Los consumos se congelan por ciclo. Los pagos y los cargos del saldo
        // anterior se reconcilian sin usar el saldo global de la cuenta.
        var existingExpenses = await context.FixedExpense
            .Where(f => f.UserID == request.UserID && f.CreditCardAccountID != null)
            .ToListAsync(cancellationToken);

        var existingExpenseIds = existingExpenses.Select(f => f.ID).ToList();
        var statementPayments = await context.Transaction
            .Where(t => t.FixedExpenseID.HasValue && existingExpenseIds.Contains(t.FixedExpenseID.Value))
            .Select(t => new { FixedExpenseID = t.FixedExpenseID!.Value, t.Date, t.Amount })
            .ToListAsync(cancellationToken);

        var defaultAccountID = await context.Account
            .Where(a => a.UserID == request.UserID && a.Type != AccountType.TarjetaCredito)
            .OrderBy(a => a.ID)
            .Select(a => a.ID)
            .FirstOrDefaultAsync(cancellationToken);

        if (defaultAccountID == 0) return 0;

        var defaultCategoryID = await context.Category
            .Where(c => c.Type != "Ingreso"
                     && (c.Name == "Tarjeta de crédito" || c.Name == "Tarjeta de credito"))
            .Select(c => c.ID)
            .FirstOrDefaultAsync(cancellationToken);

        if (defaultCategoryID == 0) return 0;

        int changes = 0;
        var newStatementsForConversion = new List<Domain.Models.FixedExpense>();
        // Un resumen USD ya existente también debe reflejar las correcciones
        // del módulo del mes vigente, incluso antes del siguiente cierre.
        var currentMonthKey = closingMonth.ToString("yyyy-MM");
        var dolarRate = await dolarService.GetDolarBolsaAsync();
        foreach (var cc in ccAccounts.Where(a => a.Currency == "USD"))
        {
            foreach (var statement in existingExpenses.Where(f => f.CreditCardAccountID == cc.ID
                && f.PaymentYearMonth == currentMonthKey && (f.Active || f.RolledOverDate.HasValue)
                && !f.LastGeneratedDate.HasValue
                && (f.StatementPurchases == null || f.Currency != "USD")))
            {
                CreditCardFinancingCalculator.ReconcileUsdStatement(statement,
                    currentCardTotals.TryGetValue(cc.ID, out var livePurchases) ? livePurchases
                        : statement.StatementPurchases ?? Math.Max(0m, statement.Amount - statement.FinancedPrincipal),
                    statementPayments.Where(p => p.FixedExpenseID == statement.ID).Sum(p => p.Amount), dolarRate);
                changes++;
            }
        }
        var collectionMonthsToSync = new HashSet<DateTime>();
        var closedGroups = new HashSet<string>();

        foreach (var cc in ccAccounts)
        {
            if (!cc.ClosingDay.HasValue || today.Day <= cc.ClosingDay.Value)
                continue;

            var dueMonth = closingMonth.AddMonths(cc.DueMonthOffset ?? 1);
            var dueMonthKey = $"{dueMonth.Year}-{dueMonth.Month:D2}";
            var dueDay = Math.Clamp(cc.DueDay ?? cc.ClosingDay.Value + 10, 1,
                DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month));
            var statementDueDate = dueMonth.AddDays(dueDay - 1);
            if (closedGroups.Add(CreditCardAccountGroupHelper.GetKey(cc)))
            {
                // El ingreso se agenda en el mes del cobro; el resumen de origen
                // se guarda aparte y se usa para calcular sus consumos.
                collectionMonthsToSync.Add(dueMonth);
            }

            // Older versions could reopen an already-paid statement after the
            // next closing date. LastGeneratedDate proves that it was settled.
            foreach (var paidSnapshot in existingExpenses.Where(f =>
                         f.CreditCardAccountID == cc.ID
                         && f.LastGeneratedDate.HasValue
                         && string.CompareOrdinal(f.PaymentYearMonth, dueMonthKey) < 0
                         && f.Amount > 0))
            {
                paidSnapshot.Amount = 0;
                paidSnapshot.Name = RemoveRemainingPrefix(paidSnapshot.Name);
                changes++;
            }

            // Reparar una sola vez la composición de resúmenes antiguos y
            // conservar los consumos y tasas capturados después de migrarlos.
            var existingStatement = existingExpenses.FirstOrDefault(f => f.CreditCardAccountID == cc.ID
                                       && f.PaymentYearMonth == dueMonthKey);
            if (existingStatement != null)
            {
                if (existingStatement.LastGeneratedDate.HasValue) continue;
                // Un resumen con composición ya capturada no depende de los
                // consumos editables. Solo reparar registros anteriores al cierre.
                if (existingStatement.StatementPurchases.HasValue && existingStatement.Currency == cc.Currency)
                {
                    if (!existingStatement.StatementClosingDate.HasValue && !existingStatement.RolledOverDate.HasValue)
                    {
                        var prior = existingExpenses.Where(f => f.CreditCardAccountID == cc.ID
                            && f.PaymentYearMonth != null && string.CompareOrdinal(f.PaymentYearMonth, dueMonthKey) < 0)
                            .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
                        CreditCardClosingHelper.Consolidate(cc, existingStatement,
                            closingMonth.AddDays(Math.Clamp(cc.ClosingDay.Value, 1, DateTime.DaysInMonth(closingMonth.Year, closingMonth.Month)) - 1),
                            statementDueDate, currentCardTotals.GetValueOrDefault(cc.ID), prior,
                            statementPayments.Where(p => p.FixedExpenseID == prior?.ID).Select(p => (p.Date, p.Amount)),
                            statementPayments.Where(p => p.FixedExpenseID == existingStatement.ID).Sum(p => p.Amount));
                        changes++;
                    }
                    continue;
                }
                if (cc.Currency != "USD")
                    existingStatement.StatementPurchases ??= Math.Max(0, currentCardTotals.GetValueOrDefault(cc.ID));
                existingStatement.StatementAnnualRate ??= CreditCardProjectionHelper.EffectiveAnnualRate(cc);
                existingStatement.StatementVatRate ??= cc.CreditCardFinancingVatRate;
                existingStatement.StatementStampRate ??= cc.CreditCardStampTaxRate;
                existingStatement.StatementDueDate ??= statementDueDate;
                var previousStatement = existingExpenses
                    .Where(f => f.CreditCardAccountID == cc.ID && f.PaymentYearMonth != null
                        && string.CompareOrdinal(f.PaymentYearMonth, dueMonthKey) < 0)
                    .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID)
                    .FirstOrDefault();
                if (cc.Currency == "ARS")
                {
                    var calculation = previousStatement == null
                        ? new CreditCardFinancingCalculator.Result(0, 0)
                        : CreditCardFinancingCalculator.Calculate(previousStatement,
                            existingStatement.StatementDueDate.Value,
                            existingStatement.StatementAnnualRate.Value,
                            statementPayments.Where(p => p.FixedExpenseID == previousStatement.ID)
                                .Select(p => (p.Date, p.Amount)),cc.CreditCardConfiguration.UseComponentMinimum);
                    var penalty=previousStatement==null?0:CreditCardFinancingCalculator.Penalty(previousStatement,existingStatement.StatementDueDate.Value,
                        cc.CreditCardConfiguration.PenaltyAnnualRate,statementPayments.Where(p=>p.FixedExpenseID==previousStatement.ID).Select(p=>(p.Date,p.Amount)));
                    existingStatement.StatementPenaltyInterest=penalty;calculation=calculation with{Interest=calculation.Interest+penalty};
                    var paymentsOnStatement = statementPayments.Where(p => p.FixedExpenseID == existingStatement.ID)
                        .Sum(p => p.Amount);
                    CreditCardFinancingCalculator.ReconcileCarriedBalance(existingStatement, calculation,
                        paymentsOnStatement, existingStatement.StatementVatRate.Value,
                        existingStatement.StatementStampRate.Value);
                }
                else if (cc.Currency == "USD")
                {
                    CreditCardFinancingCalculator.ReconcileUsdStatement(existingStatement,
                        currentCardTotals.TryGetValue(cc.ID, out var livePurchases) ? livePurchases
                            : existingStatement.StatementPurchases ?? Math.Max(0m, existingStatement.Amount - existingStatement.FinancedPrincipal),
                        statementPayments.Where(p => p.FixedExpenseID == existingStatement.ID).Sum(p => p.Amount), dolarRate);
                }
                existingStatement.StatementClosingDate ??= closingMonth.AddDays(Math.Clamp(cc.ClosingDay.Value,
                    1, DateTime.DaysInMonth(closingMonth.Year, closingMonth.Month)) - 1);
                changes++;
                continue;
            }

            var previousPendingStatements = existingExpenses
                .Where(f => f.CreditCardAccountID == cc.ID
                         && f.PaymentYearMonth != null
                         && string.CompareOrdinal(f.PaymentYearMonth, dueMonthKey) < 0
                         && !f.RolledOverDate.HasValue)
                .OrderBy(f => f.PaymentYearMonth)
                .ToList();

            var financingCalculations = cc.Currency == "ARS"
                ? previousPendingStatements.Select(f => CreditCardFinancingCalculator.Calculate(
                        f,
                        statementDueDate,
                        CreditCardProjectionHelper.EffectiveAnnualRate(cc),
                        statementPayments.Where(p => p.FixedExpenseID == f.ID)
                            .Select(p => (p.Date, p.Amount)),cc.CreditCardConfiguration.UseComponentMinimum))
                    .Where(x => x.CarriedPrincipal > 0 || x.Interest > 0)
                    .ToList()
                : [];
            var financedPrincipal = cc.Currency == "ARS"
                ? financingCalculations.Sum(x => x.CarriedPrincipal)
                : previousPendingStatements.Sum(f => Math.Max(0, f.Amount));
            var penaltyInterest=cc.Currency=="ARS"?previousPendingStatements.Sum(f=>CreditCardFinancingCalculator.Penalty(f,statementDueDate,
                cc.CreditCardConfiguration.PenaltyAnnualRate,statementPayments.Where(p=>p.FixedExpenseID==f.ID).Select(p=>(p.Date,p.Amount)))):0;
            var financingInterest = financingCalculations.Sum(x => x.Interest)+penaltyInterest;
            financingInterest = Math.Round(financingInterest, 2);
            var financingVat = Math.Round(financingInterest * cc.CreditCardFinancingVatRate / 100m, 2);

            // El módulo TC contiene los consumos vigentes del ciclo. Los pagos
            // anteriores reducen el resumen anterior, no estos nuevos consumos.
            var currentPurchases = Math.Max(0, currentCardTotals.GetValueOrDefault(cc.ID));
            var financingStampTax = cc.Currency == "ARS"
                ? Math.Round((currentPurchases + financedPrincipal + financingInterest + financingVat)
                    * cc.CreditCardStampTaxRate / 100m, 2)
                : 0m;
            var monthlyDue = currentPurchases + financedPrincipal
                + financingInterest + financingVat + financingStampTax;
            if (monthlyDue <= 0) continue;

            var financingClosingDate = dueMonth.AddDays(Math.Clamp(cc.ClosingDay.Value, 1,
                DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)) - 1);
            if (financingClosingDate <= statementDueDate)
            {
                var followingMonth = dueMonth.AddMonths(1);
                financingClosingDate = followingMonth.AddDays(Math.Clamp(cc.ClosingDay.Value, 1,
                    DateTime.DaysInMonth(followingMonth.Year, followingMonth.Month)) - 1);
            }

            var newExpense = new Domain.Models.FixedExpense
            {
                UserID = request.UserID,
                AccountID = defaultAccountID,
                CategoryID = defaultCategoryID,
                CreditCardAccountID = cc.ID,
                PaymentYearMonth = dueMonthKey,
                Name = $"Total TC - {cc.Name}",
                Amount = monthlyDue,
                Currency = cc.Currency,
                PaymentDay = Math.Min(dueDay, DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)),
                StatementDueDate = statementDueDate,
                StatementClosingDate = closingMonth.AddDays(Math.Clamp(cc.ClosingDay.Value, 1, DateTime.DaysInMonth(closingMonth.Year, closingMonth.Month)) - 1),
                FinancingClosingDate = financingClosingDate,
                Active = true,
                StartDate = dueMonth,
                FinancedPrincipal = financedPrincipal,
                StatementPurchases = currentPurchases,
                StatementAnnualRate = CreditCardProjectionHelper.EffectiveAnnualRate(cc),
                StatementPenaltyInterest = penaltyInterest,
                StatementVatRate = cc.CreditCardFinancingVatRate,
                StatementStampRate = cc.CreditCardStampTaxRate,
                FinancingInterest = financingInterest,
                FinancingVat = financingVat,
                FinancingStampTax = financingStampTax
            };

            await context.FixedExpense.AddAsync(newExpense, cancellationToken);
            newStatementsForConversion.Add(newExpense);
            foreach (var previous in previousPendingStatements)
            {
                previous.RolledOverDate = today;
                if (previous.Amount > 0)
                    previous.Active = false;
            }
            changes++;
        }

        foreach(var fresh in newStatementsForConversion.Where(f=>f.Currency=="ARS" && !f.StatementAdditionalCharges.HasValue)) {
            var card=ccAccounts.Single(a=>a.ID==fresh.CreditCardAccountID);
            var usdCards=ccAccounts.Where(a=>a.Currency=="USD" && CreditCardAccountGroupHelper.GetKey(a)==CreditCardAccountGroupHelper.GetKey(card)).Select(a=>a.ID).ToList();
            var usdPurchases=cycleTransactions.Where(t=>usdCards.Contains(t.AccountID) && t.TransactionDate.Date<=fresh.StatementClosingDate!.Value.Date).Sum(t=>t.Amount);
            var charge=Math.Round(usdPurchases*dolarRate*card.CreditCardConfiguration.UsdPerceptionRate/100m,2);
            var extraStamp=Math.Round(charge*card.CreditCardStampTaxRate/100m,2);
            fresh.StatementAdditionalCharges=charge;fresh.FinancingStampTax+=extraStamp;fresh.Amount+=charge+extraStamp;
        }
        if (newStatementsForConversion.Count > 0)
            await context.SaveChangesAsync(cancellationToken);
        var statementsForConversion = await context.FixedExpense
            .Where(f => f.UserID == request.UserID && f.CreditCardAccountID != null).ToListAsync(cancellationToken);
        changes += await CreditCardUsdPesificationHelper.ConvertOverdueAsync(
            ccAccounts, statementsForConversion, dolarService, today);
        foreach (var supplemental in statementsForConversion.Where(f => f.ID == 0))
            await context.FixedExpense.AddAsync(supplemental, cancellationToken);

        // Freeze an estimate only after the real closing is consolidated. No payment/debit is created.
        foreach (var statement in statementsForConversion.Where(f => f.StatementClosingDate.HasValue
            && !f.RolledOverDate.HasValue && !f.LastGeneratedDate.HasValue && !f.StatementMinimumPayment.HasValue))
        {
            var card = ccAccounts.FirstOrDefault(a => a.ID == statement.CreditCardAccountID);
            if (card == null) continue;
            var prior = existingExpenses.Where(f => f.CreditCardAccountID == card.ID
                && f.PaymentYearMonth != null && string.CompareOrdinal(f.PaymentYearMonth, statement.PaymentYearMonth) < 0)
                .OrderByDescending(f => f.PaymentYearMonth).ThenByDescending(f => f.ID).FirstOrDefault();
            var paidNative = prior == null ? 0 : statementPayments.Where(p => p.FixedExpenseID == prior.ID)
                .Sum(p => p.Amount) / (card.Currency == "USD" ? dolarRate : 1m);
            if (CreditCardMinimumHelper.Estimate(card, statement, prior, paidNative,
                CreditCardMinimumHelper.Classify(cycleTransactions.Where(t=>t.AccountID==card.ID
                    && t.TransactionDate.Date<=statement.StatementClosingDate.Value.Date),
                    DateTime.ParseExact(statement.PaymentYearMonth+"-01","yyyy-MM-dd",null),new DateTime(today.Year,today.Month,1),true))) changes++;
        }

        // Person collection snapshots are created for the upcoming collection
        // cycle. A card configured with a same-month due date must not recreate
        // historical person income records in the closing month.
        foreach (var collectionMonth in collectionMonthsToSync)
            changes += await SyncPersonCollectionsAsync(
                request.UserID, collectionMonth, defaultAccountID, cancellationToken);

        // Account dates may already have been advanced for the next statement.
        // Reconcile pending snapshots independently from the card's current
        // closing day, without creating a new collection cycle.
        var pendingSnapshotMonths = await context.FixedIncome
            .Where(f => f.UserID == request.UserID
                     && f.PersonID.HasValue
                     && f.CollectionYearMonth != null
                     && !f.LastGeneratedDate.HasValue
                     && f.ReceivedAmount <= 0)
            .Select(f => f.CollectionYearMonth!)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var pendingMonthKey in pendingSnapshotMonths)
        {
            if (!DateTime.TryParseExact(
                    $"{pendingMonthKey}-01", "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var pendingMonth))
                continue;
            if (collectionMonthsToSync.Any(month => month == pendingMonth))
                continue;

            changes += await SyncPersonCollectionsAsync(
                request.UserID, pendingMonth, defaultAccountID, cancellationToken, createMissing: false);
        }

        if (changes > 0)
            await context.SaveChangesAsync(cancellationToken);

        return changes;
    }

    private static string RemoveRemainingPrefix(string name)
    {
        const string prefix = "Saldo restante - ";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? name[prefix.Length..]
            : name;
    }

    private async Task<int> SyncPersonCollectionsAsync(
        int userID,
        DateTime dueMonth,
        int defaultAccountID,
        CancellationToken cancellationToken,
        bool createMissing = true)
    {
        var monthKey = $"{dueMonth.Year}-{dueMonth.Month:D2}";
        var monthEnd = dueMonth.AddMonths(1);
        var persons = await context.Person
            .Where(p => p.UserID == userID && p.Active)
            .ToListAsync(cancellationToken);
        if (persons.Count == 0) return 0;

        var personIDs = persons.Select(p => p.ID).ToList();
        var existingSnapshots = await context.FixedIncome
            .Where(f => f.UserID == userID
                     && f.PersonID.HasValue
                     && f.CollectionYearMonth == monthKey)
            .ToListAsync(cancellationToken);

        var snapshotIds = existingSnapshots.Select(f => f.ID).ToArray();
        var actualSnapshotReceipts = await context.Transaction.AsNoTracking()
            .Where(t => t.FixedIncomeID.HasValue && snapshotIds.Contains(t.FixedIncomeID.Value)
                && t.Account.UserID == userID)
            .GroupBy(t => t.FixedIncomeID!.Value).Select(g => new { Id = g.Key, Amount = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.Id, x => x.Amount, cancellationToken);
        var closedStatements = await context.FixedExpense.AsNoTracking()
            .Where(f => f.UserID == userID && f.CreditCardAccountID.HasValue && f.PaymentYearMonth == monthKey
                && f.StatementClosingDate.HasValue).ToListAsync(cancellationToken);
        var closingDates = closedStatements.GroupBy(f => f.CreditCardAccountID!.Value)
            .ToDictionary(g => g.Key, g => g.Max(f => f.StatementClosingDate!.Value));

        var cardTransactions = await context.CreditCardTransaction
            .Include(t => t.Account)
            .Include(t => t.SharedWith)
            .Where(t => t.Account.UserID == userID && t.SharedWith.Any(s => personIDs.Contains(s.PersonID)))
            .ToListAsync(cancellationToken);
        var individualCollections = await context.CreditCardTransactionCobro
            .Where(c => personIDs.Contains(c.PersonID))
            .ToListAsync(cancellationToken);
        var personTransactions = await context.Transaction
            .Include(t => t.FixedIncome)
            .Include(t => t.Category)
            .Where(t => t.PersonID.HasValue
                     && personIDs.Contains(t.PersonID.Value)
                     && t.Account != null
                     && t.Account.UserID == userID
                     && t.Date < monthEnd)
            .ToListAsync(cancellationToken);
        var personFixedExpenses = await context.FixedExpense
            .Where(f => f.PersonID.HasValue
                     && personIDs.Contains(f.PersonID.Value)
                     && f.UserID == userID
                     && f.Active)
            .ToListAsync(cancellationToken);

        var incomeCategoryID = await context.Category
            .Where(c => c.Type == "Ingreso")
            .OrderBy(c => c.ID)
            .Select(c => c.ID)
            .FirstOrDefaultAsync(cancellationToken);
        if (incomeCategoryID == 0) return 0;

        var dolarRate = await dolarService.GetDolarBolsaAsync();
        int created = 0;

        foreach (var person in persons)
        {
            if (!string.IsNullOrWhiteSpace(person.CollectionFrom)
                && string.CompareOrdinal(person.CollectionFrom, monthKey) > 0)
                continue;

            var fullCollectionCutoff = personTransactions
                .Where(t => t.PersonID == person.ID
                         && t.Category?.Type == "Ingreso"
                         && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase)
                         && ((t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) == null
                             || (t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) == monthKey)
                         && !individualCollections.Any(c => c.PersonID == person.ID
                                                         && Math.Abs((c.CreatedAt - t.Date).TotalSeconds) <= 5))
                .Select(t => (DateTime?)PersonCreditCardBalanceHelper.CollectionEffectiveDate(t.Date, t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth))
                .Max();

            var relatedCards = cardTransactions.Where(cc => cc.SharedWith.Any(s => s.PersonID == person.ID)
                && PersonCreditCardBalanceHelper.IsDueInMonth(cc,
                    dueMonth.AddMonths(-Math.Clamp(cc.Account?.DueMonthOffset ?? 1, 0, 12))))
                .Select(cc => cc.AccountID).Distinct().ToList();
            var closingReady = relatedCards.Count > 0 && relatedCards.All(id => closingDates.ContainsKey(id))
                && relatedCards.All(id => closingDates[id].Date < DateTime.Today);
            var closingDate = closingReady ? relatedCards.Max(id => closingDates[id]) : (DateTime?)null;
            var eligibleCards = cardTransactions
                .Where(cc => cc.SharedWith.Any(s => s.PersonID == person.ID)
                          && (!closingDates.TryGetValue(cc.AccountID, out var cut) || cc.TransactionDate.Date <= cut.Date)
                          && PersonCreditCardBalanceHelper.ShouldInclude(
                              cc,
                              dueMonth.AddMonths(-Math.Clamp(cc.Account?.DueMonthOffset ?? 1, 0, 12)),
                              fullCollectionCutoff,
                              individualCollections
                                  .Where(c => c.PersonID == person.ID
                                           && c.CreditCardTransactionID == cc.ID)
                                  .Select(c => PersonCreditCardBalanceHelper.CollectionEffectiveDate(c.CreatedAt, c.CollectionYearMonth))))
                .ToList();
            var cardBalance = eligibleCards.Sum(cc =>
                {
                    var amountArs = cc.Account?.Currency == "USD" ? cc.Amount * dolarRate : cc.Amount;
                    var percentage = cc.SharedWith.First(s => s.PersonID == person.ID).Percentage;
                    return Math.Round(amountArs * percentage / 100m, 2);
                });

            var statementDate = dueMonth.AddMonths(-PersonCreditCardBalanceHelper.CollectionOffset(
                cardTransactions.Where(t => t.SharedWith.Any(s => s.PersonID == person.ID))));
            var statementKey = statementDate.ToString("yyyy-MM");
            var monthCutoff = fullCollectionCutoff.HasValue && CreditCardCycleHelper.MonthStart(fullCollectionCutoff.Value) >= dueMonth
                ? fullCollectionCutoff : null;
            var fixedBalance = personFixedExpenses
                .Where(f => f.PersonID == person.ID
                         && (f.PaymentYearMonth == null || f.PaymentYearMonth == statementKey)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= statementDate)
                         && (string.IsNullOrEmpty(f.PausedMonths)
                             || !f.PausedMonths.Split(',').Select(x => x.Trim()).Contains(statementKey))
                         && (!monthCutoff.HasValue || (f.StartDate.HasValue && f.StartDate.Value > monthCutoff.Value)))
                .Sum(f => Math.Round((f.Currency == "USD" ? f.Amount * dolarRate : f.Amount)
                        * (f.PersonPercentage ?? 100m) / 100m, 2));

            var monthTransactions = personTransactions
                .Where(t => t.PersonID == person.ID
                         && t.Date.Year == statementDate.Year
                         && t.Date.Month == statementDate.Month
                         && t.Category?.Type != "Ingreso"
                         && (!monthCutoff.HasValue || t.Date > monthCutoff.Value))
                .Sum(t => Math.Round(t.Amount * (t.PersonPercentage ?? 100m) / 100m, 2));

            var hasPriorFullCollection = personTransactions.Any(t =>
                t.PersonID == person.ID
                && PersonCreditCardBalanceHelper.CollectionEffectiveDate(t.Date, t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) < dueMonth
                && t.Category?.Type == "Ingreso"
                && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase));
            var discountPlan = PersonDiscountHelper.ForMonth(person, statementDate, hasPriorFullCollection);
            var discount = discountPlan.Amount;
            var amount = Math.Round(cardBalance + fixedBalance + monthTransactions - discount, 2);
            var existingSnapshot = existingSnapshots.FirstOrDefault(f => f.PersonID == person.ID);
            if (existingSnapshot != null)
            {
                // Old snapshots may predate the actual card closing. Consolidate them once,
                // but never rewrite fully/partially collected or already consolidated accounts.
                if (closingDate.HasValue && PersonClosingSnapshotHelper.Consolidate(existingSnapshot,
                    statementKey, closingDate.Value, cardBalance + fixedBalance + monthTransactions, discountPlan,
                    actualSnapshotReceipts.GetValueOrDefault(existingSnapshot.ID), eligibleCards.Select(c => c.ID))) created++;
                continue;
            }

            if (!createMissing || (amount <= 0 && discount <= 0)) continue;

            var personSnapshot = new Domain.Models.FixedIncome
            {
                UserID = userID,
                AccountID = defaultAccountID,
                CategoryID = incomeCategoryID,
                PersonID = person.ID,
                CollectionYearMonth = monthKey,
                StatementYearMonth = statementKey,
                Name = $"Cuenta de {person.Name}",
                Amount = Math.Max(0, amount),
                PersonDiscountGrossAmount = cardBalance + fixedBalance + monthTransactions,
                PersonDiscountAmount = discount,
                PersonDiscountDetails = discountPlan.Details,
                Currency = "ARS",
                ReceiptDay = person.CollectionDay.HasValue ? Math.Min(person.CollectionDay.Value, DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)) : 0,
                Active = true,
                StartDate = dueMonth
            };
            if (closingDate.HasValue) PersonClosingSnapshotHelper.Consolidate(personSnapshot,
                statementKey, closingDate.Value, cardBalance + fixedBalance + monthTransactions, discountPlan,
                0, eligibleCards.Select(c => c.ID));
            await context.FixedIncome.AddAsync(personSnapshot, cancellationToken);
            created++;
        }

        return created;
    }
}
