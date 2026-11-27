using MediatR;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.TmpTransactions.Handlers;

public class GetTmpTransactionFormHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<GetTmpTransactionFormQuery, TmpTransactionFormDto>
{
    public async Task<TmpTransactionFormDto> Handle(GetTmpTransactionFormQuery request, CancellationToken cancellationToken)
    {
        var formDto = new TmpTransactionFormDto
        {
            DolarMep = await dolarService.GetDolarBolsaAsync()
        };

        // Categories como SelectListItem
        formDto.Categories = await context.Category
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new SelectListItem
            {
                Value = c.ID.ToString(),
                Text = c.Name
            })
            .ToListAsync(cancellationToken);

        // Accounts agrupados por moneda como SelectListItem
        var accountsRaw = await context.Account
            .AsNoTracking()
            .Where(a => a.UserID == request.UserID)
            .OrderBy(a => a.Currency).ThenBy(a => a.Name)
            .ToListAsync(cancellationToken);

        var accountsList = new List<SelectListItem>();
        var currencies = accountsRaw.Select(a => a.Currency).Distinct().ToList();

        foreach (var currency in currencies)
        {
            var group = new SelectListGroup { Name = currency };
            foreach (var acc in accountsRaw.Where(a => a.Currency == currency))
            {
                accountsList.Add(new SelectListItem
                {
                    Value = acc.ID.ToString(),
                    Text = acc.Name,
                    Group = group
                });
            }
        }
        formDto.Accounts = accountsList;

        var anchor = request.Year is >= 1900 and <= 9998 && request.Month is >= 1 and <= 12
            ? new DateTime(request.Year.Value, request.Month.Value, 1)
            : new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        // Incluir el mes elegido, no empezar siempre por el siguiente a hoy.
        var nextMonths = new List<MonthSelectionDto>();
        var date = anchor;
        for (int i = 0; i < 12; i++)
        {
            nextMonths.Add(new MonthSelectionDto
            {
                Value = date.ToString("yyyy-MM"),
                Text = date.ToString("MMMM yyyy", new System.Globalization.CultureInfo("es-ES")).ToUpper()
            });
            date = date.AddMonths(1);
        }
        formDto.NextMonths = nextMonths;

        // ✅ SIEMPRE inicializar Transaction (nunca dejarla null)
        formDto.Transaction = new TmpTransactionDto
        {
            ID = 0,
            Description = string.Empty,
            Amount = 0,
            CategoryID = 0,
            AccountID = null,
            DateTransaction = anchor.AddDays(Math.Min(DateTime.Today.Day,
                DateTime.DaysInMonth(anchor.Year, anchor.Month)) - 1),
            EsRecurrente = false
        };

        // Cargar transacción si se está editando
        if (request.ID.HasValue && request.ID.Value > 0)
        {
            var transaction = await context.TmpTransaction
                .AsNoTracking()
                .Include(t => t.Loan)
                .Include(t => t.Category)
                .Include(t => t.Account)
                .FirstOrDefaultAsync(t => t.ID == request.ID.Value && t.UserID == request.UserID, cancellationToken);

            if (transaction?.LoanID != null)
                transaction = await context.TmpTransaction.AsNoTracking().Include(t => t.Loan)
                    .Where(t => t.LoanID == transaction.LoanID && t.UserID == request.UserID)
                    .OrderBy(t => t.LoanInstallmentNumber).FirstAsync(cancellationToken);
            if (transaction != null)
            {
                formDto.Transaction = new TmpTransactionDto
                {
                    Loan = transaction.Loan == null ? null : SistemaGastos.Application.Helpers.LoanProjectionHelper.Summary(transaction.Loan),
                    LoanTerms = transaction.Loan == null ? null : new LoanTermsDto {
                        PaymentDay = transaction.Loan.PaymentDay, OriginalPrincipal = transaction.Loan.OriginalPrincipal, TotalInstallments = transaction.Loan.TotalInstallments,
                        RemainingInstallments = transaction.Loan.RemainingInstallments,
                        PayoffAmount = transaction.Loan.PayoffAmount, PayoffQuoteDate = transaction.Loan.PayoffQuoteDate },
                    LoanInstallmentNumber = transaction.LoanInstallmentNumber,
                    ID = transaction.ID,
                    Description = transaction.Description,
                    Amount = transaction.Amount,
                    Currency = transaction.Currency,
                    CategoryID = transaction.CategoryID,
                    AccountID = transaction.AccountID,
                    DateTransaction = transaction.DateTransaction,
                    EsRecurrente = transaction.EsRecurrente ?? false,
                    DistributionEndDay = transaction.DistributionEndDay,
                    ExcludedDays = transaction.ExcludedDays
                };
            }
        }

        return formDto;
    }
}
