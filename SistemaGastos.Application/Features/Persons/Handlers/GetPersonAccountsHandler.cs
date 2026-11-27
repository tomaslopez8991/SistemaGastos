using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Persons.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using System.Globalization;

namespace SistemaGastos.Application.Features.Persons.Handlers;

public class GetPersonAccountsHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<GetPersonAccountsQuery, List<PersonAccountDto>>
{
    public async Task<List<PersonAccountDto>> Handle(GetPersonAccountsQuery request, CancellationToken cancellationToken)
    {
        var culture = new CultureInfo("es-AR");
        var dolarTask = dolarService.GetDolarBolsaAsync();

        // Mes de referencia: usa el solicitado o el mes actual
        var now = DateTime.Now;
        int refYear  = request.Year  > 0 ? request.Year  : now.Year;
        int refMonth = request.Month > 0 ? request.Month : now.Month;
        var viewingDate = new DateTime(refYear, refMonth, 1);


        var persons = await context.Person
            .Where(p => p.UserID == request.UserID && p.Active)
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);

        if (persons.Count == 0) return new List<PersonAccountDto>();

        var personIds = persons.Select(p => p.ID).ToList();

        // EF Core DbContext no es thread-safe: queries secuenciales
        var personTransactions = await context.Transaction
            .Include(t => t.FixedIncome)
            .Include(t => t.Category)
            .Where(t => t.PersonID != null && personIds.Contains(t.PersonID.Value)
                     && t.Account.UserID == request.UserID
                     && t.Date < viewingDate.AddMonths(13))
            .ToListAsync(cancellationToken);

        var cardTransactions = await context.CreditCardTransaction
            .Include(t => t.Account)
            .Include(t => t.SharedWith)
            .Where(t => t.SharedWith.Any(s => personIds.Contains(s.PersonID)))
            .ToListAsync(cancellationToken);

        var cobros = await context.CreditCardTransactionCobro
            .Where(c => personIds.Contains(c.PersonID))
            .Select(c => new { c.PersonID, c.CreditCardTransactionID, c.CreatedAt, c.CollectionYearMonth })
            .ToListAsync(cancellationToken);

        var fixedExpenses = await context.FixedExpense
            .Where(f => f.PersonID != null && personIds.Contains(f.PersonID.Value) && f.Active)
            .ToListAsync(cancellationToken);
        var dolarRate = await dolarTask;
        var snapshots = await context.FixedIncome.AsNoTracking()
            .Where(f => f.UserID == request.UserID && f.PersonID.HasValue
                && f.CollectionYearMonth != null)
            .ToListAsync(cancellationToken);

        var result = new List<PersonAccountDto>();

        foreach (var person in persons)
        {
            var personCards = cardTransactions.Where(t => t.SharedWith.Any(s => s.PersonID == person.ID)).ToList();
            var offset = PersonCreditCardBalanceHelper.CollectionOffset(personCards);
            var statementDate = request.ReferenceIsCollectionMonth ? viewingDate.AddMonths(-offset) : viewingDate;
            var statementKey = statementDate.ToString("yyyy-MM");
            var explicitSnapshot = request.ReferenceIsCollectionMonth
                ? snapshots.FirstOrDefault(f => f.PersonID == person.ID && f.CollectionYearMonth == viewingDate.ToString("yyyy-MM"))
                : snapshots.FirstOrDefault(f => f.PersonID == person.ID && f.StatementYearMonth == statementKey);
            if (explicitSnapshot?.StatementYearMonth != null && DateTime.TryParseExact(explicitSnapshot.StatementYearMonth + "-01",
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var capturedStatement))
            {
                statementDate = capturedStatement;
                statementKey = capturedStatement.ToString("yyyy-MM");
            }
            var collectionDate = request.ReferenceIsCollectionMonth ? viewingDate : statementDate.AddMonths(offset);
            if (explicitSnapshot != null && DateTime.TryParseExact(explicitSnapshot.CollectionYearMonth + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var explicitPeriod)) collectionDate = explicitPeriod;
            var collectionKey = collectionDate.ToString("yyyy-MM");
            var items = new List<PersonAccountItemDto>();
            var monthWasCollected = !string.IsNullOrEmpty(person.CollectedMonths)
                && person.CollectedMonths.Split(',').Select(s => s.Trim()).Contains(collectionKey);
            var collectionCutoff = personTransactions
                .Where(t => t.PersonID == person.ID
                         && t.Category?.Type == "Ingreso"
                         && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase)
                         && ((t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) == null
                             || (t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) == collectionKey)
                         && !cobros.Any(c => c.PersonID == person.ID
                                          && Math.Abs((c.CreatedAt - t.Date).TotalSeconds) <= 5))
                .Select(t => (DateTime?)PersonCreditCardBalanceHelper.CollectionEffectiveDate(t.Date, t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth))
                .Max();

            var monthCutoff = collectionCutoff.HasValue && CreditCardCycleHelper.MonthStart(collectionCutoff.Value) >= collectionDate
                ? collectionCutoff : null;
            foreach (var t in personTransactions.Where(t => t.Date.Year == statementDate.Year && t.Date.Month == statementDate.Month
                                                    && t.PersonID == person.ID
                                                    && t.Category?.Type != "Ingreso"
                                                    && (!monthCutoff.HasValue || t.Date > monthCutoff.Value)))
            {
                var pct = t.PersonPercentage ?? 100m;
                var attributed = Math.Round(t.Amount * pct / 100m, 2);
                bool isPayment = t.Category?.Type == "Ingreso";

                items.Add(new PersonAccountItemDto
                {
                    Description = t.Description,
                    OriginalAmount = t.Amount,
                    // Cobros (Ingreso) restan la deuda; gastos la suman
                    Amount = isPayment ? -attributed : attributed,
                    AmountFmt = (isPayment ? "-" : "") + attributed.ToString("C", culture),
                    Type = isPayment ? "Payment" : "Transaction",
                    TypeLabel = isPayment ? "Cobro recibido" : "Transacción",
                    Percentage = pct,
                    Date = t.Date,
                    DateFmt = t.Date.ToString("dd/MM/yyyy")
                });
            }

            foreach (var cc in personCards)
            {
                var pct = cc.SharedWith.FirstOrDefault(s => s.PersonID == person.ID)?.Percentage ?? 100m;

                string typeLabel;
                if ((cc.Installments ?? 1) > 1)
                    typeLabel = $"TC ({PersonCreditCardBalanceHelper.InstallmentInMonth(cc, statementDate)}/{cc.Installments})"
                        + (PersonCreditCardBalanceHelper.IsFinalInstallmentInMonth(cc, statementDate) ? " · última cuota" : "");
                else if (cc.Fixed)
                    typeLabel = "TC cargo fijo";
                else
                    typeLabel = "Tarjeta de crédito";

                var amountArs = cc.Account?.Currency == "USD" ? cc.Amount * dolarRate : cc.Amount;
                var attributed = Math.Round(amountArs * pct / 100m, 2);
                var collectionDates = cobros
                    .Where(c => c.PersonID == person.ID && c.CreditCardTransactionID == cc.ID)
                    .Select(c => PersonCreditCardBalanceHelper.CollectionEffectiveDate(c.CreatedAt, c.CollectionYearMonth))
                    .ToList();
                if (!PersonCreditCardBalanceHelper.ShouldInclude(
                        cc, statementDate, collectionCutoff, collectionDates, request.IncludeFinalInstallments))
                    continue;

                var isCobrado = false;

                items.Add(new PersonAccountItemDto
                {
                    CollectionYearMonth = PersonCreditCardBalanceHelper.CollectionMonth(cc, statementDate).ToString("yyyy-MM"),
                    Description    = cc.Description,
                    OriginalAmount = cc.Amount,
                    Amount         = attributed,
                    AmountFmt      = attributed.ToString("C", culture),
                    Type           = "CreditCard",
                    TypeLabel      = typeLabel,
                    Percentage     = pct,
                    Date           = cc.TransactionDate,
                    DateFmt        = cc.TransactionDate.ToString("dd/MM/yyyy"),
                    TransactionID  = cc.ID,
                    IsCobrado      = isCobrado
                });
            }

            foreach (var fe in fixedExpenses.Where(f => f.PersonID == person.ID
                                                    && (f.PaymentYearMonth == null || f.PaymentYearMonth == statementKey)
                                                    && (f.StartDate == null || new DateTime(f.StartDate.Value.Year, f.StartDate.Value.Month, 1) <= statementDate)
                                                    && (string.IsNullOrEmpty(f.PausedMonths) || !f.PausedMonths.Split(',').Select(s => s.Trim()).Contains(statementKey))
                                                    && (!monthCutoff.HasValue
                                                        || (f.StartDate.HasValue && f.StartDate.Value > monthCutoff.Value))))
            {
                var pct = fe.PersonPercentage ?? 100m;
                var amountArs = fe.Currency == "USD" ? fe.Amount * dolarRate : fe.Amount;
                var attributed = Math.Round(amountArs * pct / 100m, 2);
                items.Add(new PersonAccountItemDto
                {
                    Description = fe.Name,
                    OriginalAmount = fe.Amount,
                    Amount = attributed,
                    AmountFmt = attributed.ToString("C", culture),
                    Type = "FixedExpense",
                    TypeLabel = "Gasto fijo",
                    Percentage = pct,
                    Date = DateTime.Now,
                    DateFmt = "Recurrente"
                });
            }

            if (monthWasCollected && !collectionCutoff.HasValue)
                items.Clear();

            items = items.OrderByDescending(i => i.Date).ToList();
            decimal total    = items.Sum(i => i.Amount);
            var hasPriorFullCollection = personTransactions.Any(t =>
                t.PersonID == person.ID
                && PersonCreditCardBalanceHelper.CollectionEffectiveDate(t.Date, t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) < collectionDate
                && t.Category?.Type == "Ingreso"
                && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase));
            var discountPlan = PersonDiscountHelper.ForMonth(person, statementDate, hasPriorFullCollection);
            decimal discount = discountPlan.Amount;
            var discountDetails = discountPlan.Details;
            decimal netOwed  = total - discount;
            bool isCollected = monthWasCollected && items.Count == 0;
            if (isCollected) { discount = 0; netOwed = 0; }

            var snapshot = explicitSnapshot ?? snapshots.FirstOrDefault(f => f.PersonID == person.ID && f.CollectionYearMonth == collectionKey);
            if (snapshot != null)
            {
                // El cierre reemplaza, no suma, la deuda calculada desde consumos.
                // Amount es el total congelado; ReceivedAmount registra los cobros.
                var received = Math.Max(snapshot.ReceivedAmount, personTransactions
                    .Where(t => t.FixedIncomeID == snapshot.ID).Sum(t => t.Amount));
                netOwed = snapshot.LastGeneratedDate.HasValue || monthWasCollected
                    ? 0m : Math.Max(0m, snapshot.Amount - received);
                total = netOwed;
                discount = 0m; // Cierres anteriores sin desglose conservan su importe.
                if (snapshot.PersonDiscountGrossAmount.HasValue)
                {
                    discount = snapshot.PersonDiscountAmount;
                    discountDetails = snapshot.PersonDiscountDetails;
                    total = Math.Max(0, snapshot.PersonDiscountGrossAmount.Value - received);
                    netOwed = snapshot.LastGeneratedDate.HasValue || monthWasCollected ? 0 : total - discount;
                }
                isCollected = snapshot.LastGeneratedDate.HasValue || monthWasCollected;
                items = netOwed > 0 ? new List<PersonAccountItemDto>
                {
                    new() { Description = snapshot.Name, OriginalAmount = snapshot.Amount,
                        Amount = netOwed, AmountFmt = netOwed.ToString("C", culture),
                        Type = "ClosedStatement", TypeLabel = "Cuenta cerrada del mes",
                        Percentage = 100m, Date = statementDate, DateFmt = statementDate.ToString("MM/yyyy") }
                } : new();
            }

            // Keep inactive snapshots as tombstones: falling back to live consumptions would resurrect a removed account.
            if(snapshot != null && !snapshot.Active) {
                netOwed=0; total=0; discount=0; items.Clear();
            }

            result.Add(new PersonAccountDto
            {
                DiscountTotalAmount = person.DiscountAmount,
                DiscountInstallments = person.DiscountInstallments,
                DiscountStartYearMonth = person.DiscountStartYearMonth,
                DiscountDescription = person.DiscountDescription,
                DiscountInstallmentNumber = discountPlan.InstallmentNumber,
                DiscountRemainingInstallments = discountPlan.RemainingInstallments,
                DiscountDetails = discountDetails,
                CollectionYearMonth = collectionKey, StatementYearMonth = statementKey,
                PersonID          = person.ID,
                PersonName        = person.Name,
                TotalOwed         = total,
                TotalOwedFmt      = total.ToString("C", culture),
                DiscountAmount    = discount,
                DiscountAmountFmt = discount > 0 ? discount.ToString("C", culture) : string.Empty,
                NetOwed           = netOwed,
                NetOwedFmt        = netOwed.ToString("C", culture),
                CollectionDay        = person.CollectionDay,
                CollectionFrom       = person.CollectionFrom,
                IsCollectedThisMonth = isCollected,
                Items             = items
            });
        }

        return result;
    }
}
