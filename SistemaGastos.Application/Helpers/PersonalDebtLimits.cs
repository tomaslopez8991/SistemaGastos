using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
namespace SistemaGastos.Application.Helpers;

public static class PersonalDebtLimits
{
    public static decimal MinimumBalance(Account account, bool overdraftEnabled)
        => account.Currency == "ARS" && account.Type == AccountType.Banco && overdraftEnabled
            ? -AccountInterestSetting.MaximumOverdraftArs : 0m;
    public static async Task<decimal> MinimumBalanceAsync(IApplicationDbContext context, Account account, CancellationToken ct)
        => MinimumBalance(account, await context.AccountInterestSetting.AnyAsync(s => s.UserID == account.UserID
            && s.AccountID == account.ID && s.Enabled, ct));
}
