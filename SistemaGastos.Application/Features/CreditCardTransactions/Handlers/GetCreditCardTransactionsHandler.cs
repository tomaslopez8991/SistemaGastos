using MediatR;
using AutoMapper;
using AutoMapper.QueryableExtensions; // Importante para ProjectTo
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.Transactions.Handlers;

public class GetCreditCardTransactionsHandler(IApplicationDbContext context, ICurrentUserService user)
    : IRequestHandler<GetCreditCardTransactionsQuery, CreditCardTransactionSearchResultDto>
{
    public async Task<CreditCardTransactionSearchResultDto> Handle(GetCreditCardTransactionsQuery request, CancellationToken cancellationToken)
    {
        // Validamos usuario
        if (user.UserId == null) return new CreditCardTransactionSearchResultDto([], 0, new(0, 0, 0, 0, 0, 0));

        // 1. Consulta Base (Filtrada por ID de usuario, más seguro que Username)
        var query = context.CreditCardTransaction.AsNoTracking()
            .Include(t => t.Category)
            .Include(t => t.Account)
            .Include(t => t.SharedWith).ThenInclude(s => s.Person)
            .Where(t => t.Account != null
                     && t.Account.Login != null
                     && t.Account.Login.ID == user.UserId)
            .AsQueryable();

        // 2. Filtro de Búsqueda (Keyword) - Lógica de tu snippet
        if (!string.IsNullOrEmpty(request.Keyword))
        {
            var k = request.Keyword; // Variable local para EF
            query = query.Where(t =>
                t.Description.Contains(k) ||
                t.Category.Name.Contains(k) ||
                t.Account.Currency.Contains(k));
        }

        if (request.AccountID.HasValue)
            query = query.Where(t => t.AccountID == request.AccountID.Value);

        if (request.CategoryID.HasValue)
            query = query.Where(t => t.CategoryID == request.CategoryID.Value);
        else if (!string.IsNullOrWhiteSpace(request.CategoryName))
            query = query.Where(t => t.Category.Name == request.CategoryName);

        if (request.PersonID == 0)
            query = query.Where(t => t.SharedWith.Sum(s => (decimal?)s.Percentage) == null || t.SharedWith.Sum(s => s.Percentage) < 100);
        else if (request.PersonID.HasValue)
            query = query.Where(t => t.SharedWith.Any(s => s.PersonID == request.PersonID.Value));
        if (request.Installments.HasValue)
            query = query.Where(t => (t.Installments ?? 1) == request.Installments.Value);
        if (request.Fixed.HasValue)
            query = query.Where(t => t.Fixed == request.Fixed.Value);
        if (request.DateFrom.HasValue)
            query = query.Where(t => t.TransactionDate >= request.DateFrom.Value.Date);
        if (request.DateTo.HasValue)
            query = query.Where(t => t.TransactionDate < request.DateTo.Value.Date.AddDays(1));

        // 3. Contar Total (Para la paginación)
        var total = await query.CountAsync(cancellationToken);

        var matching = await query.ToListAsync(cancellationToken);
        decimal Share(SistemaGastos.Domain.Models.CreditCardTransaction t) => request.PersonID == 0
            ? Math.Max(0, 100 - t.SharedWith.Sum(s => s.Percentage)) / 100m
            : request.PersonID.HasValue ? t.SharedWith.Where(s => s.PersonID == request.PersonID).Sum(s => s.Percentage) / 100m : 1m;
        decimal Total(bool fixedValue, string currency) => matching.Where(t => t.Fixed == fixedValue && t.Account.Currency == currency)
            .Sum(t => Math.Round(t.Amount * Share(t), 2));
        var totals = new CreditCardTotalsDto(
            Total(false, "ARS") + Total(true, "ARS"),
            Total(false, "USD") + Total(true, "USD"),
            Total(true, "ARS"),
            Total(true, "USD"),
            Total(false, "ARS"),
            Total(false, "USD"));

        // 4. Obtener Datos Paginados y Proyectar a DTO
        var data = await query
            .OrderByDescending(t => t.TransactionDate)
            .Skip(request.Offset)
            .Take(request.Limit)
            .Select(t => new CreditCardTransactionDto
            {
                ID = t.ID,
                Description = t.Description,
                Amount = request.PersonID == 0
                    ? Math.Round(t.Amount * (100 - (t.SharedWith.Sum(s => (decimal?)s.Percentage) ?? 0)) / 100m, 2)
                    : request.PersonID.HasValue ? Math.Round(t.Amount * t.SharedWith.Where(s => s.PersonID == request.PersonID).Sum(s => s.Percentage) / 100m, 2) : t.Amount,
                TransactionDate = t.TransactionDate,
                CategoryName = t.Category.Name,
                AccountName = t.Account.Name,
                Currency = t.Account.Currency,
                ActualInstallment = t.ActualInstallment ?? 0,
                Installments = t.Installments ?? 1,
                Fixed = t.Fixed,
                SharedWith = t.SharedWith.Select(s => new CreditCardTransactionPersonDto(s.PersonID, s.Percentage, s.Person == null ? "" : s.Person.Name)).ToList()
            })
            .ToListAsync(cancellationToken);

        // 5. Respuesta en formato PagedResult (equivale a tu new { results, total })
        return new CreditCardTransactionSearchResultDto(data, total, totals);
    }
}
