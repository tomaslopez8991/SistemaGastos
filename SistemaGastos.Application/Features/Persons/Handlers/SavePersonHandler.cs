using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Persons.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Persons.Handlers;

public class SavePersonHandler(IApplicationDbContext context) : IRequestHandler<SavePersonCommand, int>
{
    public async Task<int> Handle(SavePersonCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("El nombre es requerido.");
        if (request.CollectionDay is < 1 or > 31) throw new ArgumentException("El día de cobro debe estar entre 1 y 31.");
        if (request.DiscountAmount is < 0 || request.DiscountAmount != decimal.Round(request.DiscountAmount ?? 0, 2) && request.DiscountAmount.HasValue)
            throw new ArgumentException("El saldo a descontar debe ser positivo y tener como máximo dos decimales.");
        if (request.UpdateDiscountPlan && request.DiscountAmount is > 0)
        {
            if (request.DiscountInstallments is null or < 1 or > 360
                || request.DiscountAmount < request.DiscountInstallments / 100m)
                throw new ArgumentException("Indicá entre 1 y 360 cuotas, de al menos un centavo cada una.");
            if (!PersonDiscountHelper.TryMonth(request.DiscountStartYearMonth, out _))
                throw new ArgumentException("Indicá el mes de inicio del descuento.");
        }
        if (request.DiscountDescription?.Length > 240) throw new ArgumentException("El concepto admite hasta 240 caracteres.");
        var person = request.ID > 0 ? await context.Person.FirstOrDefaultAsync(p => p.ID == request.ID && p.UserID == request.UserID, cancellationToken) : null;
        if (request.ID > 0 && person == null) return 0;
        if (person != null && !request.UpdateCollectionSettings && !request.UpdateDiscountPlan)
        {
            person.Name = request.Name.Trim();
            await context.SaveChangesAsync(cancellationToken);
            return person.ID;
        }
        var old = new Person { DiscountAmount = person?.DiscountAmount, DiscountInstallments = person?.DiscountInstallments,
            DiscountStartYearMonth = person?.DiscountStartYearMonth, DiscountDescription = person?.DiscountDescription };
        person ??= new Person { UserID = request.UserID, Active = true };
        var changed = request.UpdateDiscountPlan || old.DiscountAmount != request.DiscountAmount;
        person.Name = request.Name.Trim();
        person.CollectionDay = request.CollectionDay;
        person.CollectionFrom = request.CollectionFrom;
        person.DiscountAmount = request.DiscountAmount is > 0 ? request.DiscountAmount : null;
        if (request.UpdateDiscountPlan)
        {
            person.DiscountInstallments = person.DiscountAmount.HasValue ? request.DiscountInstallments : null;
            person.DiscountStartYearMonth = person.DiscountAmount.HasValue ? request.DiscountStartYearMonth : null;
            person.DiscountDescription = person.DiscountAmount.HasValue ? request.DiscountDescription?.Trim() : null;
        }
        if (request.ID == 0) context.Person.Add(person);
        else if (changed)
        {
            var editFrom = PersonDiscountHelper.TryMonth(request.DiscountStartYearMonth, out var requestedStart)
                ? requestedStart : CreditCardCycleHelper.MonthStart(DateTime.Today);
            var offsets = await context.CreditCardTransaction.Where(t => t.Account.UserID == request.UserID
                && t.SharedWith.Any(s => s.PersonID == person.ID)).Select(t => t.Account.DueMonthOffset ?? 1).ToListAsync(cancellationToken);
            var offset = Math.Clamp(offsets.DefaultIfEmpty(0).Max(), 0, 12);
            var snapshots = await context.FixedIncome.Where(f => f.UserID == request.UserID && f.PersonID == person.ID
                && f.CollectionYearMonth != null && !f.LastGeneratedDate.HasValue).ToListAsync(cancellationToken);
            var payments = await context.Transaction.Include(t => t.FixedIncome).Include(t => t.Category)
                .Where(t => t.PersonID == person.ID && t.Account.UserID == request.UserID).ToListAsync(cancellationToken);
            var collected = (person.CollectedMonths ?? "").Split(',').Select(m => m.Trim()).ToHashSet();
            foreach (var snapshot in snapshots)
            {
                if (!PersonDiscountHelper.TryMonth(snapshot.CollectionYearMonth, out var collection)) continue;
                var statement = PersonDiscountHelper.TryMonth(snapshot.StatementYearMonth, out var known) ? known : collection.AddMonths(-offset);
                if (statement < editFrom || collected.Contains(snapshot.CollectionYearMonth!)) continue;
                snapshot.ReceivedAmount = Math.Max(snapshot.ReceivedAmount, payments.Where(t => t.FixedIncomeID == snapshot.ID).Sum(t => t.Amount));
                var hadPrior = payments.Any(t => t.Category?.Type == "Ingreso" && t.Description.StartsWith("Cobro:", StringComparison.OrdinalIgnoreCase)
                    && PersonCreditCardBalanceHelper.CollectionEffectiveDate(t.Date, t.PersonCollectionYearMonth ?? t.FixedIncome?.CollectionYearMonth) < collection);
                var gross = snapshot.PersonDiscountGrossAmount ?? snapshot.Amount + PersonDiscountHelper.ForMonth(old, statement, hadPrior).Amount;
                PersonDiscountHelper.ConfigureSnapshot(snapshot, gross, PersonDiscountHelper.ForMonth(person, statement, hadPrior));
                snapshot.StatementYearMonth ??= statement.ToString("yyyy-MM");
            }
        }
        await context.SaveChangesAsync(cancellationToken);
        return person.ID;
    }
}
