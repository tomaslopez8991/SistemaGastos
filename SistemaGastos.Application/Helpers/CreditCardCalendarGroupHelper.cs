using System.Globalization;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Helpers;

/// <summary>Groups display rows only, after native-currency projection and account cashflow are computed.</summary>
public static class CreditCardCalendarGroupHelper
{
    public static List<DailyBalanceItemDto> Group(IEnumerable<DailyBalanceItemDto> items,
        IEnumerable<Account> accounts, decimal mep)
    {
        var cards = accounts.ToDictionary(a => a.ID);
        var rows = items.ToList();
        foreach (var item in rows.Where(x => x.TcAccountId.HasValue && cards.ContainsKey(x.TcAccountId.Value)))
        {
            var card = cards[item.TcAccountId!.Value];
            var rate = card.Currency == "USD" ? mep : 1m;
            if (rate <= 0) throw new InvalidOperationException("Cotización MEP inválida.");
            item.TcCurrency = card.Currency;
            item.TcExchangeRate = rate;
            item.TcNativeAmount = item.Amount / rate;
            item.TcNativeTotalAmount = (item.TcTotalAmount ?? item.Amount) / rate;
        }
        var grouped = rows.Where(x => x.TcCurrency != null).GroupBy(x =>
        {
            var card = cards[x.TcAccountId!.Value];
            var key = string.IsNullOrWhiteSpace(card.CreditCardGroupName) && string.IsNullOrWhiteSpace(card.Name)
                ? $"account:{card.ID}" : CreditCardAccountGroupHelper.GetKey(card);
            return (card.UserID, Key: key, x.Day, x.FundingAccountId);
        });
        foreach (var group in grouped)
        {
            var components = group.OrderBy(x => x.TcCurrency == "ARS" ? 0 : 1).ToList();
            // Keep a currency breakdown even when the other currency has already been paid.
            if (components.Select(x => x.TcCurrency).Distinct().Count() < 2) continue;
            var first = components[0];
            var uniqueStatements = components.GroupBy(x => (x.TcAccountId, x.SourceId)).Select(g => g.First()).ToList();
            var amount = components.Sum(x => x.Amount);
            var total = uniqueStatements.Sum(x => x.TcTotalAmount ?? x.Amount);
            var groupCards = components.Select(x => cards[x.TcAccountId!.Value]).DistinctBy(x => x.ID);
            var aggregate = new DailyBalanceItemDto
            {
                Description = CreditCardAccountGroupHelper.GetDisplayName(groupCards),
                SourceType = "TarjetaCredito", Day = first.Day, IsIncome = false,
                IsOverdue = components.Any(x => x.IsOverdue),
                Amount = amount, AmountFmt = amount.ToString("C", CultureInfo.GetCultureInfo("es-AR")),
                TcAutomaticMinimumProjection = components.Any(x=>x.TcAutomaticMinimumProjection),
                TcAccountId = first.TcAccountId, TcTotalAmount = total,
                TcMinimumAmount = uniqueStatements.Sum(x => x.TcMinimumAmount ?? 0),
                TcIsRemainingBalance = components.Any(x => x.TcIsRemainingBalance),
                FundingAccountId = first.FundingAccountId, FundingAccountName = first.FundingAccountName,
                FundingAccountAssumed = components.Any(x => x.FundingAccountAssumed),
                IsDistributed = components.Any(x => x.IsDistributed), TcComponents = components,
                CanReschedule = components.All(x => x.CanReschedule)
                    && components.Select(x => x.ScheduleOriginalDay).Distinct().Count() == 1,
                ScheduleSourceType = first.ScheduleSourceType, ScheduleSourceId = first.ScheduleSourceId,
                ScheduleOriginalDay = first.ScheduleOriginalDay
            };
            var index = rows.IndexOf(components[0]);
            rows.RemoveAll(x => components.Contains(x));
            rows.Insert(Math.Min(index, rows.Count), aggregate);
        }
        return rows;
    }
}
