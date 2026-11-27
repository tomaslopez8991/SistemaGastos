using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Transactions.Handlers;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
internal static class CardPersonFilterRegression
{
    public static async Task RunAsync()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), o => o.EnableNullChecks(false)).Options);
        var login = new Login { ID = 4 };
        var account = new Account { ID = 1, UserID = 4, Login = login, Currency = "ARS", Name = "Visa" };
        var category = new Category { ID = 1, Name = "Prueba" };
        var person = new Person { ID = 1, Name = "Andres", UserID = 4 };
        db.AddRange(login, account, category, person);
        for (var i=1; i<=3; i++)
        {
            var t = new CreditCardTransaction { ID = i, Account = account, Category = category, Amount = i == 3 ? 40 : 100,
                TransactionDate = DateTime.Today, Description = "Consumo" };
            if (i < 3) t.SharedWith.Add(new CreditCardTransactionPerson { Person = person, Percentage = i == 1 ? 50 : 100 });
            db.Add(t);
        }
        await db.SaveChangesAsync(default);
        var handler = new GetCreditCardTransactionsHandler(db, new User());
        var own = await handler.Handle(new(null, 1, 0, PersonID: 0), default);
        if (own.Total != 2 || own.Totals.TotalArs != 90) throw new Exception("Yo must include only own remainder, with totals before pagination");
        Console.WriteLine("PASS Yo filters unassigned and partial own consumption with totals across every matching page");
        var other = await handler.Handle(new(null, 10, 0, PersonID: 1), default);
        if (other.Totals.TotalArs != 150 || other.Results.Sum(x => x.Amount) != 150) throw new Exception("Person rows and totals must use assigned percentages");
        Console.WriteLine("PASS Named person totals and rows match attributed percentages");
        var usd = new Account {ID=2,UserID=4,Login=login,Currency="USD",Name="Santander Visa"};
        var foreignLogin = new Login {ID=5};
        var foreign = new Account {ID=3,UserID=5,Login=foreignLogin,Currency="ARS",Name="Otra tarjeta"};
        db.AddRange(usd,foreignLogin,foreign,
            new CreditCardTransaction {ID=4,Account=usd,Category=category,Amount=20,TransactionDate=DateTime.Today,Description="USD"},
            new CreditCardTransaction {ID=5,Account=foreign,Category=category,Amount=999,TransactionDate=DateTime.Today,Description="Ajeno"});
        await db.SaveChangesAsync(default);
        var selected = await handler.Handle(new(null,1,0,AccountID:1),default);
        if(selected.Total!=3 || selected.Results.Count!=1 || selected.Totals.TotalArs!=240 || selected.Totals.TotalUsd!=0)
            throw new Exception("Selected card totals must cover all its rows before pagination and exclude other currencies/cards");
        var combined=await handler.Handle(new(null,10,0,PersonID:0,AccountID:1),default);
        if(combined.Total!=2 || combined.Totals.TotalArs!=90)throw new Exception("Card and person filters must combine");
        var dollars=await handler.Handle(new(null,10,0,AccountID:2),default);
        if(dollars.Total!=1 || dollars.Totals.TotalArs!=0 || dollars.Totals.TotalUsd!=20)throw new Exception("USD card must remain independent");
        foreach(var id in new[]{3,999}) {
            var empty=await handler.Handle(new(null,10,0,AccountID:id),default);
            if(empty.Total!=0 || empty.Totals.TotalArs!=0 || empty.Totals.TotalUsd!=0)throw new Exception("Unknown or foreign card must expose no rows/totals");
        }
        var all=await handler.Handle(new(null,10,0),default);
        if(all.Total!=4 || all.Totals.TotalArs!=240 || all.Totals.TotalUsd!=20)throw new Exception("All cards must restore only the current user's consumptions");
        Console.WriteLine("PASS Card filter applies before totals/pagination, combines with own-share filter, separates currencies and isolates other owners");
    }
    private sealed class User : ICurrentUserService
    {
        public int? UserId => 4;
        public string? Username => "test";
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
    }
}
