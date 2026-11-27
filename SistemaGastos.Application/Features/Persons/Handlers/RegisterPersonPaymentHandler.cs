using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Persons.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Features.Persons.Queries;
using System.Globalization;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Persons.Handlers;

public class RegisterPersonPaymentHandler(IApplicationDbContext context, IDolarService? dolarService = null)
    : IRequestHandler<RegisterPersonPaymentCommand, bool>
{
    public async Task<bool> Handle(RegisterPersonPaymentCommand request, CancellationToken cancellationToken)
    {
        var person = await context.Person
            .FirstOrDefaultAsync(p => p.ID == request.PersonID && p.UserID == request.UserID, cancellationToken);

        if (person is null) return false;

        var account = await context.Account
            .FirstOrDefaultAsync(a => a.ID == request.AccountID && a.UserID == request.UserID, cancellationToken);

        if (account is null) return false;

        // Buscar o crear una categoría "Cobros" de tipo Ingreso
        var category = await context.Category
            .FirstOrDefaultAsync(c => c.Type == "Ingreso", cancellationToken);

        if (category is null) return false;

        if (request.Amount <= 0) return false;
        var monthKey = request.CollectionYearMonth ?? DateTime.Today.ToString("yyyy-MM");
        if (!DateTime.TryParseExact(monthKey + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var collectionPeriod)) return false;
        if (request.CreditCardTransactionID.HasValue && !await context.CreditCardTransaction.AnyAsync(t =>
            t.ID == request.CreditCardTransactionID && t.SharedWith.Any(s => s.PersonID == person.ID), cancellationToken)) return false;
        var snapshot = await context.FixedIncome.FirstOrDefaultAsync(f =>
            f.UserID == request.UserID && f.PersonID == person.ID
            && f.CollectionYearMonth == monthKey, cancellationToken);
        if (request.CreditCardTransactionID.HasValue && (person.DiscountInstallments.HasValue || snapshot?.PersonDiscountAmount > 0))
        {
            var offsets = await context.CreditCardTransaction.Where(t => t.Account.UserID == request.UserID
                && t.SharedWith.Any(s => s.PersonID == person.ID)).Select(t => t.Account.DueMonthOffset ?? 1).ToListAsync(cancellationToken);
            var statement = collectionPeriod.AddMonths(-Math.Clamp(offsets.DefaultIfEmpty(0).Max(), 0, 12));
            if (PersonDiscountHelper.ForMonth(person, statement).Amount > 0 || snapshot?.PersonDiscountAmount > 0)
                return false; // Con compensación se cobra el neto completo, no cada consumo bruto.
        }
        if (snapshot == null && request.CollectionYearMonth != null && !request.CreditCardTransactionID.HasValue)
        {
            if (dolarService == null) return false;
            var accountView = (await new GetPersonAccountsHandler(context, dolarService).Handle(
                new GetPersonAccountsQuery(request.UserID, collectionPeriod.Year, collectionPeriod.Month, ReferenceIsCollectionMonth: true), cancellationToken))
                .Single(p => p.PersonID == person.ID);
            if (accountView.NetOwed <= 0 || request.Amount > accountView.NetOwed) return false;
            snapshot = new SistemaGastos.Domain.Models.FixedIncome { UserID = request.UserID, PersonID = person.ID, AccountID = account.ID, CategoryID = category.ID,
                Name = "Cuenta de " + person.Name, CollectionYearMonth = monthKey, StatementYearMonth = accountView.StatementYearMonth,
                Amount = accountView.NetOwed, PersonDiscountGrossAmount = accountView.TotalOwed,
                PersonDiscountAmount = accountView.DiscountAmount, PersonDiscountDetails = accountView.DiscountDetails, Currency = "ARS", Active = true, ReceiptDay = person.CollectionDay ?? 1, StartDate = collectionPeriod };
            context.FixedIncome.Add(snapshot);
        }
        if (snapshot != null)
        {
            var previouslyReceived = await context.Transaction.Where(t => t.FixedIncomeID == snapshot.ID)
                .SumAsync(t => t.Amount, cancellationToken);
            snapshot.ReceivedAmount = Math.Max(snapshot.ReceivedAmount, previouslyReceived);
            var remaining = Math.Max(0m, snapshot.Amount - snapshot.ReceivedAmount);
            if (request.Amount <= 0 || request.Amount > remaining || snapshot.LastGeneratedDate.HasValue)
                return false;
            snapshot.ReceivedAmount += request.Amount;
            snapshot.ReceiptProgressYearMonth = monthKey;
            if (snapshot.ReceivedAmount >= snapshot.Amount)
                snapshot.LastGeneratedDate = DateTime.Now;
        }

        // Crear transacción de pago recibido, atribuida a la persona
        var payment = new Transaction
        {
            Description = request.CreditCardTransactionID.HasValue
                ? $"Cobro consumo: {person.Name}"
                : $"Cobro: {person.Name}",
            Amount = request.Amount,
            Date = DateTime.Now,
            AccountID = request.AccountID,
            CategoryID = category.ID,
            FixedIncomeID = snapshot?.ID,
            PersonCollectionYearMonth = request.CollectionYearMonth,
            FixedIncome = snapshot, PersonID = request.PersonID
        };

        // Acreditar en la cuenta
        account.Balance += request.Amount;

        // Un consumo individual no liquida toda la cuenta mensual.
        if (!request.CreditCardTransactionID.HasValue
            && (snapshot == null || snapshot.ReceivedAmount >= snapshot.Amount))
        {
            var currentMonthKey = monthKey;
            var existingMonths = string.IsNullOrEmpty(person.CollectedMonths)
                ? new List<string>()
                : person.CollectedMonths.Split(',').Select(s => s.Trim()).ToList();
            if (!existingMonths.Contains(currentMonthKey))
            {
                existingMonths.Add(currentMonthKey);
                person.CollectedMonths = string.Join(',', existingMonths);
            }
        }

        await context.Transaction.AddAsync(payment, cancellationToken);

        if (request.CreditCardTransactionID.HasValue)
        {
            var cobro = new CreditCardTransactionCobro
            {
                CollectionYearMonth = request.CollectionYearMonth,
                PersonID = request.PersonID,
                CreditCardTransactionID = request.CreditCardTransactionID.Value
            };
            await context.CreditCardTransactionCobro.AddAsync(cobro, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
