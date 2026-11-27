using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
namespace SistemaGastos.Application.Helpers;
public static class OwnershipGuard
{
    public static int RequireUser(ICurrentUserService user) => user.UserId is > 0 ? user.UserId.Value : throw new UnauthorizedAccessException("Sesión inválida.");
    public static async Task LinksAsync(IApplicationDbContext db, int userId, int? accountId, int categoryId, int? personId, CancellationToken ct, bool creditCard = false)
    {
        if (userId <= 0) throw new UnauthorizedAccessException("Sesión inválida.");
        if (accountId.HasValue && !await db.Account.AnyAsync(a => a.ID == accountId && a.UserID == userId && (!creditCard || a.Type == AccountType.TarjetaCredito), ct))
            throw new UnauthorizedAccessException("Recurso no disponible.");
        if (!await db.Category.AnyAsync(c => c.ID == categoryId, ct)) throw new FluentValidation.ValidationException("Categoría inválida.");
        if (personId.HasValue && !await db.Person.AnyAsync(p => p.ID == personId && p.UserID == userId, ct)) throw new UnauthorizedAccessException("Recurso no disponible.");
    }
    public static async Task PersonsAsync(IApplicationDbContext db, int userId, IEnumerable<int> ids, CancellationToken ct)
    {
        var all = ids.Distinct().ToList();
        if (all.Count > 0 && await db.Person.CountAsync(p => all.Contains(p.ID) && p.UserID == userId, ct) != all.Count)
            throw new UnauthorizedAccessException("Recurso no disponible.");
    }
}
