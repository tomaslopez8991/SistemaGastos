using SistemaGastos.Application.Helpers;
using AutoMapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Transactions.Handlers;

public class UpdateCreditCardTransactionHandler(IApplicationDbContext context, IMapper mapper, ICurrentUserService currentUser)
    : IRequestHandler<UpdateCreditCardTransactionCommand, bool>
{
    public async Task<bool> Handle(UpdateCreditCardTransactionCommand request, CancellationToken cancellationToken)
    {
        var userId = OwnershipGuard.RequireUser(currentUser);
        var dto = request.Dto;
        if (dto.IsCashAdvance && dto.IsStatementCharge)
            throw new ArgumentException("Un consumo no puede ser adelanto y cargo a la vez.");
        using var dbTransaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await context.CreditCardTransaction
                .Include(t => t.Account)
                .Include(t => t.Category)
                .Include(t => t.SharedWith)
                .FirstOrDefaultAsync(t => t.ID == dto.ID && t.Account.UserID == userId, cancellationToken);

            if (existing == null) return false;

            await OwnershipGuard.LinksAsync(context, userId, dto.AccountID, dto.CategoryID, null, cancellationToken, true);
            await OwnershipGuard.PersonsAsync(context, userId, dto.SharedWith?.Select(p => p.PersonID) ?? [], cancellationToken);
            // 1. REVERTIR SALDO ANTERIOR
            if (existing.Account != null && existing.Category != null)
            {
                if (existing.Category.Type == "Gasto")
                {
                    existing.Account.Balance += existing.Amount;
                }
                else if (existing.Category.Type == "Ingreso")
                {
                    existing.Account.Balance -= existing.Amount;
                }
            }

            // 2. ACTUALIZAR CAMPOS
            mapper.Map(dto, existing);

            // Reemplazar atribuciones a personas
            existing.SharedWith.Clear();
            if (dto.SharedWith != null)
            {
                foreach (var sw in dto.SharedWith)
                {
                    existing.SharedWith.Add(new CreditCardTransactionPerson
                    {
                        PersonID = sw.PersonID,
                        Percentage = sw.Percentage
                    });
                }
            }

            // 3. APLICAR NUEVO SALDO
            // Necesitamos recargar Cuenta/Categoria por si el usuario las cambió en el Edit
            var newAccount = await context.Account.FindAsync([dto.AccountID], cancellationToken);
            var newCategory = await context.Category.FindAsync([dto.CategoryID], cancellationToken);

            if (newAccount != null && newCategory != null)
            {
                if (newCategory.Type == "Gasto") newAccount.Balance -= dto.Amount;
                else if (newCategory.Type == "Ingreso") newAccount.Balance += dto.Amount;
            }

            await context.SaveChangesAsync(cancellationToken);
            await dbTransaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await dbTransaction.RollbackAsync(cancellationToken);
            throw;
        }
    }
}