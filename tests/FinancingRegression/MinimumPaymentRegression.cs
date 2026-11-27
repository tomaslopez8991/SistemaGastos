using SistemaGastos.Application.Helpers;
using Microsoft.EntityFrameworkCore;
using AutoMapper;
using SistemaGastos.Data;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.Accounts.Handlers;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
internal static class MinimumPaymentRegression
{
    private static void Check(bool value, string name)
    { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
    public static async Task RunAsync()
    {
        var card = new Account { Currency = "ARS", MinimumPaymentManualOverride = 809630m };
        var prior = new FixedExpense { Amount = 5838822.68m };
        var current = new FixedExpense { Amount = 9347490.78m };
        Check(CreditCardMinimumHelper.Estimate(card, current, prior, 809630m)
            && current.StatementMinimumPayment == 1138311.32m,
            "Closing minimum uses prior gross before payments and estimates November at 1138311.32 ARS");
        Check(current.StatementMinimumEstimatedPercentage == 12.1777207264m,
            "Estimated minimum freezes the prior proportion instead of reusing an obsolete manual amount");
        var pending = CreditCardProjectionHelper.GetPendingPaymentArs(card,
            new FixedExpense { Amount = current.Amount - 100000m, StatementMinimumPayment = current.StatementMinimumPayment },
            TcProjectionMode.Minimo, null, 1500, 100000m);
        Check(pending == 1038311.32m, "Partial payments reduce the estimated minimum once");
        var future = new FixedExpense { Amount = 10000000m };
        CreditCardMinimumHelper.Estimate(card, future, current, 0);
        Check(future.StatementMinimumPayment == 1217772.07m,
            "Future closings carry the frozen proportion forward automatically");
        current.StatementMinimumPayment = 1200000m; current.StatementMinimumEstimatedPercentage = null;
        Check(!CreditCardMinimumHelper.Estimate(card, current, prior, 809630m)
            && current.StatementMinimumPayment == 1200000m, "Bank-entered statement minimum cannot be overwritten by an estimate");
        var explicitRate = new FixedExpense { Amount = 2000000m };
        card.MinimumPaymentPercentage = 15m;
        CreditCardMinimumHelper.Estimate(card, explicitRate, prior, 809630m);
        Check(explicitRate.StatementMinimumPayment == 300000m,
            "An explicitly configured minimum percentage applies to the new closing");
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), x => x.EnableNullChecks(false)).Options);
        var login = new Login { ID = 4 };
        var account = new Account { ID = 12, UserID = 4, Login = login, Name = "Visa", Currency = "ARS",
            Type = AccountType.TarjetaCredito, MinimumPaymentManualOverride = 809630m };
        var closing = new FixedExpense { ID = 56, UserID = 4, CreditCardAccountID = 12, PaymentYearMonth = "2026-11",
            StatementClosingDate = new DateTime(2026,10,29), StatementMinimumPayment = 1138311.32m,
            StatementMinimumEstimatedPercentage = 12.1777207264m, Amount = 9347490.78m };
        db.AddRange(login, account, closing); await db.SaveChangesAsync(default);
        var mapper = new MapperConfiguration(c => { c.CreateMap<UpdateAccountDto, Account>(); c.CreateMap<Account, AccountDto>(); }).CreateMapper();
        var accounts = await new GetAccountsHandlers(db, mapper, new User(4)).Handle(
            new SistemaGastos.Application.Features.Accounts.Queries.GetAccountsQuery(), default);
        Check(accounts.Single().EffectiveMinimumPayment == 1138311.32m && accounts.Single().MinimumPaymentIsEstimated
            && accounts.Single().MinimumPaymentManualOverride == 809630m,
            "Account cards show the captured estimated minimum while preserving the configured historical reference");
        var dto = new UpdateAccountDto(12, "Visa", "ARS", 0, null, null, AccountType.TarjetaCredito,
            null, null, null, null, null, 809630m) { ConfirmStatementMinimum = true };
        await new UpdateAccountHandler(db, mapper, new User(4)).Handle(new(dto), default);
        Check(closing.StatementMinimumPayment == 809630m && closing.StatementMinimumEstimatedPercentage == null
            && closing.Amount == 9347490.78m && await db.Transaction.CountAsync() == 0,
            "Explicit bank confirmation overrides an estimate even when equal to the prior manual amount, without a payment");
        Check(!await new UpdateAccountHandler(db, mapper, new User(5)).Handle(new(dto), default),
            "Minimum confirmation cannot modify another user's card");
    }
    private sealed class User(int id) : ICurrentUserService
    {
        public int? UserId => id;
        public string? Username => "test";
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
    }
}
