using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Categories.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;

namespace SistemaGastos.Application.Features.Categories.Handlers;

public class SaveCategoryHandler(IApplicationDbContext context, ICurrentUserService currentUser)
    : IRequestHandler<SaveCategoryCommand, int>
{
    public async Task<int> Handle(SaveCategoryCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAdmin) throw new UnauthorizedAccessException("Acceso denegado.");
        var dto = request.Dto;
        var name = dto.Name.Trim();
        var type = string.Equals(dto.Type, "Ingreso", StringComparison.OrdinalIgnoreCase) ? "Ingreso" : "Gasto";
        var description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
        var icon = dto.Icon.Trim();
        var color = dto.Color.ToUpperInvariant();

        var normalizedName = name.ToLower();
        var nameExists = await context.Category.AnyAsync(
            category => category.ID != dto.ID && category.Name.ToLower() == normalizedName,
            cancellationToken);
        if (nameExists)
        {
            throw new InvalidOperationException("Ya existe una categoría con ese nombre.");
        }

        Category entity;
        if (dto.ID > 0)
        {
            entity = await context.Category.FindAsync([dto.ID], cancellationToken)
                ?? throw new KeyNotFoundException("Categoría no encontrada.");
            if (entity.Type != type && (await context.Transaction.AnyAsync(t => t.CategoryID == entity.ID, cancellationToken)
                || await context.CreditCardTransaction.AnyAsync(t => t.CategoryID == entity.ID, cancellationToken)
                || await context.FixedExpense.AnyAsync(t => t.CategoryID == entity.ID, cancellationToken)
                || await context.FixedIncome.AnyAsync(t => t.CategoryID == entity.ID, cancellationToken)
                || await context.TmpTransaction.AnyAsync(t => t.CategoryID == entity.ID, cancellationToken)))
                throw new FluentValidation.ValidationException("No podés cambiar el tipo de una categoría utilizada. Creá otra categoría.");
            entity.Name = name;
            entity.Type = type;
            entity.Description = description;
            entity.Icon = icon;
            entity.Color = color;
        }
        else
        {
            entity = new Category
            {
                Name = name,
                Type = type,
                Description = description,
                Icon = icon,
                Color = color
            };
            context.Category.Add(entity);
        }

        await context.SaveChangesAsync(cancellationToken);
        return entity.ID;
    }
}
