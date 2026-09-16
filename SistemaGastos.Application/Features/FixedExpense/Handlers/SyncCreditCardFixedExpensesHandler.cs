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
                account.ClosingDay ??= schedule.ClosingDay;
                account.DueDay ??= schedule.DueDay;
                account.DueMonthOffset ??= schedule.DueMonthOffset;
            }
        }

        var currentCardTotals = await context.CreditCardTransaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserID)
            .GroupBy(t => t.AccountID)
            .Select(g => new { AccountID = g.Key, Total = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountID, x => x.Total, cancellationToken);

        // A generated statement is a snapshot. A later synchronization must
        // never recalculate it from the card's live balance.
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
        var dueMonthsToSync = new HashSet<DateTime>();
        var closedGroups = new HashSet<string>();

        foreach (var cc in ccAccounts)
        {
            if (!cc.ClosingDay.HasValue || today.Day <= cc.ClosingDay.Value)
                continue;

            var dueMonth = closingMonth.AddMonths(cc.DueMonthOffset ?? 1);
            var dueMonthKey = $"{dueMonth.Year}-{dueMonth.Month:D2}";
            if (closedGroups.Add(CreditCardAccountGroupHelper.GetKey(cc)))
            {
                // Si el vencimiento quedó configurado en el mismo mes, el
                // cobro a personas pertenece al próximo ciclo cobrable.
                var collectionMonth = dueMonth > closingMonth
                    ? dueMonth
                    : closingMonth.AddMonths(1);
                dueMonthsToSync.Add(collectionMonth);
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

            // Idempotency: after closing, only payment operations may reduce
            // the amount of this statement.
            if (existingExpenses.Any(f => f.CreditCardAccountID == cc.ID
                                       && f.PaymentYearMonth == dueMonthKey))
                continue;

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
                        closingMonth.AddDays(cc.ClosingDay.Value - 1),
                        cc.CreditCardFinancingAnnualRate,
                        statementPayments.Where(p => p.FixedExpenseID == f.ID)
                            .Select(p => (p.Date, p.Amount))))
                    .Where(x => x.CarriedPrincipal > 0 || x.Interest > 0)
                    .ToList()
                : [];
            var financedPrincipal = financingCalculations.Sum(x => x.CarriedPrincipal);
            var financingInterest = financingCalculations.Sum(x => x.Interest);
            financingInterest = Math.Round(financingInterest, 2);
            var financingVat = Math.Round(financingInterest * cc.CreditCardFinancingVatRate / 100m, 2);

            // Balance se actualiza al crear consumos y al registrar pagos. Es la
            // fuente autoritativa del capital vigente; sumar además el resumen
            // anterior duplicaría el saldo parcialmente pagado.
            var currentPurchases = Math.Abs(cc.Balance);
            var financingStampTax = cc.Currency == "ARS"
                ? Math.Round((currentPurchases + financedPrincipal + financingInterest + financingVat)
                    * cc.CreditCardStampTaxRate / 100m, 2)
                : 0m;
            var monthlyDue = currentPurchases
                + financingInterest + financingVat + financingStampTax;
            if (monthlyDue <= 0) continue;

            var dueDay = cc.DueDay ?? cc.ClosingDay.Value + 10;
            var statementDueDate = dueMonth.AddDays(Math.Clamp(dueDay, 1,
                DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)) - 1);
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
                FinancingClosingDate = financingClosingDate,
                Active = true,
                StartDate = dueMonth,
                FinancedPrincipal = financedPrincipal,
                FinancingInterest = financingInterest,
                FinancingVat = financingVat,
                FinancingStampTax = financingStampTax
            };

            await context.FixedExpense.AddAsync(newExpense, cancellationToken);
            foreach (var previous in previousPendingStatements)
            {
                previous.RolledOverDate = today;
                if (previous.Amount > 0)
                    previous.Active = false;
            }
            changes++;
        }

        // Person collection snapshots are created for the upcoming collection
        // cycle. A card configured with a same-month due date must not recreate
        // historical person income records in the closing month.
        foreach (var dueMonth in dueMonthsToSync)
            changes += await SyncPersonCollectionsAsync(
                request.UserID, dueMonth, defaultAccountID, cancellationToken);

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
            if (dueMonthsToSync.Any(month => month == pendingMonth))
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
            .Where(p => p.UserID == userID && p.Active && p.CollectionDay.HasValue)
            .ToListAsync(cancellationToken);
        if (persons.Count == 0) return 0;

        var personIDs = persons.Select(p => p.ID).ToList();
        var existingSnapshots = await context.FixedIncome
            .Where(f => f.UserID == userID
                     && f.PersonID.HasValue
                     && f.CollectionYearMonth == monthKey)
            .ToListAsync(cancellationToken);

        var cardTransactions = await context.CreditCardTransaction
            .Include(t => t.Account)
            .Include(t => t.SharedWith)
            .Where(t => t.SharedWith.Any(s => personIDs.Contains(s.PersonID)))
            .ToListAsync(cancellationToken);
        var individualCollections = await context.CreditCardTransactionCobro
            .Where(c => personIDs.Contains(c.PersonID))
            .ToListAsync(cancellationToken);
        var personTransactions = await context.Transaction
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
                         && !individualCollections.Any(c => c.PersonID == person.ID
                                                         && Math.Abs((c.CreatedAt - t.Date).TotalSeconds) <= 5))
                .Select(t => (DateTime?)t.Date)
                .Max();

            var cardBalance = cardTransactions
                .Where(cc => cc.SharedWith.Any(s => s.PersonID == person.ID)
                          && PersonCreditCardBalanceHelper.ShouldInclude(
                              cc,
                              dueMonth,
                              fullCollectionCutoff,
                              individualCollections
                                  .Where(c => c.PersonID == person.ID
                                           && c.CreditCardTransactionID == cc.ID)
                                  .Select(c => c.CreatedAt)))
                .Sum(cc =>
                {
                    var amountArs = cc.Account?.Currency == "USD" ? cc.Amount * dolarRate : cc.Amount;
                    var percentage = cc.SharedWith.First(s => s.PersonID == person.ID).Percentage;
                    return amountArs * percentage / 100m;
                });

            var fixedBalance = personFixedExpenses
                .Where(f => f.PersonID == person.ID
                         && (f.PaymentYearMonth == null || f.PaymentYearMonth == monthKey)
                         && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= dueMonth)
                         && (string.IsNullOrEmpty(f.PausedMonths)
                             || !f.PausedMonths.Split(',').Select(x => x.Trim()).Contains(monthKey)))
                .Sum(f => (f.Currency == "USD" ? f.Amount * dolarRate : f.Amount)
                        * (f.PersonPercentage ?? 100m) / 100m);

            var monthTransactions = personTransactions
                .Where(t => t.PersonID == person.ID
                         && t.Date.Year == dueMonth.Year
                         && t.Date.Month == dueMonth.Month
                         && t.Category?.Type != "Ingreso"
                         && (!fullCollectionCutoff.HasValue || t.Date > fullCollectionCutoff.Value))
                .Sum(t => t.Amount * (t.PersonPercentage ?? 100m) / 100m);

            var hasPriorFullCollection = personTransactions.Any(t =>
                t.PersonID == person.ID
                && t.Date < dueMonth
                && t.Category?.Type == "Ingreso"
                && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase));
            var discount = hasPriorFullCollection ? 0m : person.DiscountAmount ?? 0m;
            var amount = Math.Round(cardBalance + fixedBalance + monthTransactions - discount, 2);
            var existingSnapshot = existingSnapshots.FirstOrDefault(f => f.PersonID == person.ID);
            if (existingSnapshot != null)
            {
                // El cierre congela la deuda de la persona. Altas, cambios o
                // bajas posteriores pertenecen al próximo ciclo.
                continue;
            }

            if (!createMissing || amount <= 0) continue;

            await context.FixedIncome.AddAsync(new Domain.Models.FixedIncome
            {
                UserID = userID,
                AccountID = defaultAccountID,
                CategoryID = incomeCategoryID,
                PersonID = person.ID,
                CollectionYearMonth = monthKey,
                Name = $"Cuenta de {person.Name}",
                Amount = amount,
                Currency = "ARS",
                ReceiptDay = Math.Min(person.CollectionDay!.Value, DateTime.DaysInMonth(dueMonth.Year, dueMonth.Month)),
                Active = true,
                StartDate = dueMonth
            }, cancellationToken);
            created++;
        }

        return created;
    }
}
