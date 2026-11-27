using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
internal static class PersonClosingRegression
{
    private static void Check(bool value, string name)
    { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
    public static async Task RunAsync()
    {
        var snapshot = new FixedIncome { Amount = 471728.85m, StatementYearMonth = "2026-10", CollectionYearMonth = "2026-11" };
        var discount = new PersonDiscountHelper.Discount(0,0,0,null);
        Check(PersonClosingSnapshotHelper.Consolidate(snapshot,"2026-10",new(2026,10,29),608686.05m,discount,0,new[]{956,968})
            && snapshot.Amount == 608686.05m && snapshot.PersonDiscountGrossAmount == 608686.05m,
            "Angela closing includes the missing 136957.20 without duplicating her original receivable");
        Check(snapshot.StatementConsolidationDetails!.Contains("471728.85") && snapshot.StatementConsolidationDetails.Contains("968"),
            "Person closing records previous amount and contributing card transaction IDs");
        Check(!PersonClosingSnapshotHelper.Consolidate(snapshot,"2026-10",new(2026,10,29),900000,discount,0,[]) && snapshot.Amount==608686.05m,
            "A consolidated person's account cannot change on later refreshes");
        foreach(var type in new[]{0,1,2})
        {
            var collected = new FixedIncome { Amount=100, ReceivedAmount=type==0?1:0, LastGeneratedDate=type==1?DateTime.Today:null };
            Check(!PersonClosingSnapshotHelper.Consolidate(collected,"2026-10",new(2026,10,29),200,discount,type==2?1:0,[]) && collected.Amount==100,
                "Person reconciliation preserves partial, settled or actual-receipt-backed accounts " + type);
        }
        if(DateTime.Today.Day<=1)return;
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);
        var next=month.AddMonths(1);
        var bank=new Account{ID=1,UserID=4,Type=AccountType.Banco,Currency="ARS"};
        var card=new Account{ID=12,UserID=4,Type=AccountType.TarjetaCredito,Currency="ARS",Name="Visa",ClosingDay=1,DueDay=11,DueMonthOffset=1};
        var person=new Person{ID=1,UserID=4,Name="Angela",Active=true,CollectionDay=4};
        var unscheduled=new Person{ID=2,UserID=4,Name="Sin día de cobro",Active=true};
        var income=new FixedIncome{ID=27,UserID=4,AccountID=1,CategoryID=2,PersonID=1,Name="Cuenta de Angela",Active=true,
            Amount=471728.85m,StatementYearMonth=month.ToString("yyyy-MM"),CollectionYearMonth=next.ToString("yyyy-MM"),ReceiptDay=4};
        db.AddRange(bank,card,person,unscheduled,income,new Category{ID=1,Name="Tarjeta de crédito",Type="Gasto"},new Category{ID=2,Name="Cobros",Type="Ingreso"},
            new FixedExpense{ID=56,UserID=4,AccountID=1,CategoryID=1,CreditCardAccountID=12,Currency="ARS",Active=true,Amount=608736.05m,
                StatementPurchases=608736.05m,StatementClosingDate=month,StatementDueDate=next.AddDays(10),PaymentYearMonth=next.ToString("yyyy-MM")});
        for(var i=0;i<3;i++)db.Add(new CreditCardTransaction{ID=i+1,Account=card,AccountID=12,CategoryID=1,
            Amount=new[]{471728.85m,107000m,29957.20m}[i],Fixed=i==0,TransactionDate=month,
            SharedWith=new List<CreditCardTransactionPerson>{new(){Person=person,PersonID=1,Percentage=100}}});
        db.Add(new CreditCardTransaction{ID=4,Account=card,AccountID=12,CategoryID=1,Amount=50,TransactionDate=month,
            SharedWith=new List<CreditCardTransactionPerson>{new(){Person=unscheduled,PersonID=2,Percentage=100}}});
        await db.SaveChangesAsync(default);
        var rates=new Rates();var sync=new SyncCreditCardFixedExpensesHandler(db,rates);
        await sync.Handle(new(4,month.Year,month.Month),default);
        Check(income.Amount==608686.05m && income.StatementClosingDate==month && await db.Transaction.CountAsync()==0,
            "Closing synchronization repairs an early person snapshot when the real parent card closing is available");
        Check(await db.FixedIncome.AnyAsync(f=>f.PersonID==2 && f.Amount==50 && f.ReceiptDay==0),
            "Closing generates an independent receivable even without a configured collection day");
        var accounts=await new GetPersonAccountsHandler(db,rates).Handle(new(4,next.Year,next.Month,ReferenceIsCollectionMonth:true),default);
        Check(accounts.Single(p=>p.PersonID==1).NetOwed==608686.05m && accounts.Single(p=>p.PersonID==1).StatementYearMonth==month.ToString("yyyy-MM"),
            "Collection-month lookup returns October's closing in November rather than the next statement");
        db.CreditCardTransaction.RemoveRange(db.CreditCardTransaction);await db.SaveChangesAsync(default);
        await sync.Handle(new(4,month.Year,month.Month),default);
        Check(income.Amount==608686.05m,"Later edits cannot reopen a person's consolidated closing");
        Check(await db.FixedIncome.AnyAsync(f=>f.PersonID==2 && f.Amount==50),
            "Unscheduled receivables survive clearing their original card consumption");
    }
    private sealed class Rates:IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);
        public Task<decimal> GetDolarTarjetaAsync()=>throw new Exception("No card taxes");
    }
}
