using SistemaGastos.Application.Helpers;
using AutoMapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Transactions.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Transactions.Handlers;

// IRequestHandler<Comando, Respuesta>
public class CreateBulkCreditCardTransactionsHandler(IApplicationDbContext context, IMapper mapper, ICurrentUserService currentUser)
    : IRequestHandler<CreateBulkCreditCardTransactionsCommand, bool>
{
    public async Task<bool> Handle(CreateBulkCreditCardTransactionsCommand request, CancellationToken cancellationToken)
    {
        var userId = OwnershipGuard.RequireUser(currentUser);
        if (request.Transactions.Any(dto => dto.IsCashAdvance && dto.IsStatementCharge))
            throw new ArgumentException("Un consumo no puede ser adelanto y cargo a la vez.");

        foreach (var dto in request.Transactions)
        {
            await OwnershipGuard.LinksAsync(context, userId, dto.AccountID, dto.CategoryID, null, cancellationToken, true);
            await OwnershipGuard.PersonsAsync(context, userId, dto.SharedWith?.Select(p => p.PersonID) ?? [], cancellationToken);
        }
        // 1. Iniciamos la transacción de BD AQUÍ (en la lógica de negocio)
        using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var dtos = request.Transactions;

            // 2. Optimizaciones (Copiado de lo que hicimos antes)
            var accountIds = dtos.Select(d => d.AccountID).Distinct().ToList();
            var categoryIds = dtos.Select(d => d.CategoryID).Distinct().ToList();

            var accounts = await context.Account
                .Where(a => accountIds.Contains(a.ID) && a.UserID == userId)
                .ToListAsync(cancellationToken);

            var categories = await context.Category
                .Where(c => categoryIds.Contains(c.ID))
                .ToListAsync(cancellationToken);

            // 3. Procesamiento
            foreach (var dto in dtos)
            {
                var account = accounts.FirstOrDefault(a => a.ID == dto.AccountID);
                var category = categories.FirstOrDefault(c => c.ID == dto.CategoryID);

                if (account == null || category == null)
                    throw new Exception($"Datos inconsistentes para: {dto.Description}");

                var entity = mapper.Map<CreditCardTransaction>(dto);

                if (category.Type == "Gasto") account.Balance -= dto.Amount;
                else if (category.Type == "Ingreso") account.Balance += dto.Amount;

                context.CreditCardTransaction.Add(entity);

                if (dto.SharedWith != null)
                {
                    foreach (var sw in dto.SharedWith)
                    {
                        entity.SharedWith.Add(new CreditCardTransactionPerson
                        {
                            PersonID = sw.PersonID,
                            Percentage = sw.Percentage
                        });
                    }
                }
            }

            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);

            return true; // Éxito
        }
        catch (Exception)
        {
            await dbTransaction.RollbackAsync(cancellationToken);
            throw; // Re-lanzamos la excepción para que el controlador o un middleware la capturen
        }
    }
}