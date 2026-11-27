using Microsoft.EntityFrameworkCore;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.Budgets.Handlers;
internal static class BudgetInformationalRegression
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
    public static async Task RunAsync(){
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);
        db.AddRange(new Account{ID=1,UserID=1,Name="Banco",Type=AccountType.Banco,Currency="ARS",Balance=1000},
            new Account{ID=2,UserID=1,Name="Visa USD",Type=AccountType.TarjetaCredito,Currency="USD"},
            new Account{ID=3,UserID=2,Name="Ajena",Type=AccountType.Banco,Currency="ARS"},
            new Category{ID=1,Name="Comidas",Type="Gasto"},new Category{ID=2,Name="Servicios",Type="Gasto",Icon="fa-solid fa-house",Color="#123456"},
            new Category{ID=3,Name="Sueldo",Type="Ingreso"},new Category{ID=4,Name="Sin consumo",Type="Gasto"},
            new Budget{ID=1,UserID=1,CategoryID=1,AmountLimit=1000,PeriodYear=month.Year,PeriodMonth=month.Month,DistributionMode="Selected",DistributionDays="28"},
            new Transaction{ID=1,AccountID=1,CategoryID=1,Amount=100,Date=month,Description="Comida"},
            new Transaction{ID=2,AccountID=1,CategoryID=2,Amount=40,Date=month,Description="Servicio"},
            new Transaction{ID=3,AccountID=1,CategoryID=3,Amount=300,Date=month,Description="Ingreso"},
            new Transaction{ID=4,AccountID=3,CategoryID=2,Amount=900,Date=month,Description="Ajeno"},
            new Transaction{ID=5,AccountID=1,CategoryID=2,Amount=70,Date=month.AddMonths(1),Description="Otro mes"},
            new FixedExpense{ID=1,UserID=1,AccountID=1,CategoryID=2,CreditCardAccountID=2,Amount=999,Name="Resumen"},
            new Transaction{ID=6,AccountID=1,CategoryID=2,Amount=999,FixedExpenseID=1,Date=month,Description="Pago tarjeta"},
            new CreditCardTransaction{ID=1,AccountID=2,CategoryID=2,Amount=2,TransactionDate=month,Description="Servicio USD"});
        await db.SaveChangesAsync(default);
        var handler=new GetBudgetTabHandler(db,new Rates());
        var calendar=await handler.Handle(new(1,month.Month,month.Year),default);
        var board=await handler.Handle(new(1,month.Month,month.Year,IncludeInformationalCategories:true),default);
        Check(calendar.Count==1 && !calendar[0].IsInformational && board.Count==2,
            "Calendar/default budget queries exclude informational categories while the full dashboard can opt in");
        var info=board.Single(b=>b.IsInformational);
        Check(info.CategoryId==2 && info.Spent==240 && info.CategoryName=="Servicios" && info.CategoryColor=="#123456",
            "Informational spending combines monthly cash and converted card consumption without double counting the card payment or other users/months");
        Check(info.ID==0 && info.Limit==0 && info.DistributionMode=="None" && info.DailyAvailable.Count==0 && !info.ShowPacingAlert,
            "Informational cards have no persisted budget, limit, distribution or forecast alert");
        var actual=board.Where(b=>!b.IsInformational).Single();
        Check(actual.Spent==100 && actual.Limit==1000 && actual.DailyAvailable.Sum(x=>x.Value)==calendar[0].DailyAvailable.Sum(x=>x.Value)
            && !board.Any(b=>b.IsInformational && b.CategoryId==1),
            "Budget balance and calendar distribution stay unchanged and budgeted categories are not duplicated in the informational section");
        var next=month.AddMonths(1);var onlyInfo=await handler.Handle(new(1,next.Month,next.Year,true),default);
        Check(onlyInfo.Count==1 && onlyInfo[0].IsInformational && onlyInfo[0].Spent==70,
            "A month without configured budgets can still display its registered category spending");
        Check(await db.Budget.CountAsync()==1 && await db.Transaction.CountAsync()==6 && db.Account.Single(a=>a.ID==1).Balance==1000 && !db.ChangeTracker.HasChanges(),
            "Informational dashboard reads create no budgets, transactions or account balance changes");
    }
    sealed class Rates:IDolarService{public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(100m);public Task<decimal> GetDolarTarjetaAsync()=>Task.FromResult(100m);}
}
