using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Infraestructure.Services;
internal static class LegacySettledPendingRegression
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
    public static async Task RunAsync(){
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);var prior=month.AddMonths(-1);var interestMonth=month.AddMonths(-2);
        var bank=new Account{ID=1,UserID=1,Name="Banco",Type=AccountType.Banco,Currency="ARS",Balance=10000};
        db.AddRange(bank,new Category{ID=1,Name="Ingresos",Type="Ingreso"},new Category{ID=8,Name="Intereses",Type="Gasto"},
            new FixedIncome{ID=1,UserID=1,AccountID=1,CategoryID=1,Name="Clases EDT",Amount=270000,Active=true,StartDate=month.AddMonths(-5),ReceiptDay=10},
            new FixedIncome{ID=2,UserID=1,AccountID=1,CategoryID=1,Name="Pendiente real",Amount=90,Active=true,StartDate=prior,ReceiptDay=10},
            new FixedIncome{ID=3,UserID=1,AccountID=1,CategoryID=1,Name="Cobro parcial explícito",Amount=1000,ReceivedAmount=200,Active=true,StartDate=prior,CollectionYearMonth=prior.ToString("yyyy-MM"),ReceiptDay=10},
            new FixedExpense{ID=1,UserID=1,AccountID=1,CategoryID=8,Name="Intereses por descubierto - Banco",Amount=128546.36m,Active=true,StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),PaymentDay=7},
            new FixedExpense{ID=2,UserID=1,AccountID=1,CategoryID=8,Name="IVA 21% sobre interés por descubierto - Banco",Amount=26994.74m,Active=true,StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),PaymentDay=7},
            new FixedExpense{ID=3,UserID=1,AccountID=1,CategoryID=8,Name="Impuesto de sellos por descubierto - Banco",Amount=840.92m,Active=true,StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),PaymentDay=7},
            new Transaction{ID=10,AccountID=1,CategoryID=8,FixedExpenseID=1,Amount=143004.69m,Date=prior.AddDays(6)},
            new AccountInterestMonthlyCharge{ID=1,UserID=1,AccountID=1,Year=interestMonth.Year,Month=interestMonth.Month,TotalInterest=128546.36m,TransactionID=10});
        var amounts=new[]{180000m,250000m,220000m,230000m,260000m};
        for(var i=0;i<5;i++)db.Transaction.Add(new(){ID=20+i,AccountID=1,CategoryID=1,FixedIncomeID=1,Amount=amounts[i],Date=month.AddMonths(i-5).AddDays(9),Description="Cobro: Clases EDT"});
        await db.SaveChangesAsync(default);
        var pending=await OverdueProjectionHelper.LoadAsync(db,1,DateTime.Today,1500,default);
        Check(!pending.Any(i=>i.SourceType=="IngresoFijo" && i.SourceId==1),
            "Historical fully received recurring income does not become a shortfall against today's larger editable amount");
        Check(pending.Any(i=>i.SourceType=="IngresoFijo" && i.SourceId==2 && i.Amount==90)
            && pending.Any(i=>i.SourceType=="IngresoFijo" && i.SourceId==3 && i.Amount==800),
            "Missing receipts and explicitly tracked partial receipts remain real pending income");
        Check(!pending.Any(i=>i.SourceType=="GastoFijo" && new long?[]{1,2,3}.Contains(i.SourceId)),
            "A recorded account-period liquidation covers its generated interest and tax siblings without requiring three separate payments");
        var settled=await InterestExpenseHelper.SettledPeriodsAsync(db,1,default);
        Check(settled.Contains($"1:{prior:yyyy-MM}") && (await InterestExpenseHelper.SettledPeriodsAsync(db,2,default)).Count==0,
            "Grouped liquidation recognition is isolated by user, account and accrual period");
        db.AddRange(new Account{ID=2,UserID=1,Name="Otra cuenta",Type=AccountType.Banco,Currency="ARS"},
            new Transaction{ID=11,AccountID=2,CategoryID=8,Amount=100,Date=prior.AddDays(6),Description="Intereses sin impuestos"},
            new AccountInterestMonthlyCharge{ID=2,UserID=1,AccountID=2,Year=interestMonth.Year,Month=interestMonth.Month,TotalInterest=100,TransactionID=11},
            new FixedExpense{ID=4,UserID=1,AccountID=2,CategoryID=8,Amount=21,Active=true,Name="IVA sobre intereses por descubierto",StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),PaymentDay=7});
        await db.SaveChangesAsync(default);
        pending=await OverdueProjectionHelper.LoadAsync(db,1,DateTime.Today,1500,default);
        Check(pending.Any(i=>i.SourceType=="GastoFijo" && i.SourceId==4),
            "An interest-only payment does not silently settle its separately pending taxes");
        var carolina=new Person{ID=1,UserID=1,Name="Carolina",Active=true,CollectionDay=1,CollectionFrom=prior.ToString("yyyy-MM")};
        db.AddRange(carolina,new FixedIncome{ID=4,UserID=1,AccountID=1,CategoryID=1,PersonID=1,Name="Cuenta de Carolina",Amount=6000.03m,
            Active=false,StartDate=prior,CollectionYearMonth=prior.ToString("yyyy-MM"),ReceiptDay=1});
        await db.SaveChangesAsync(default);
        var people=await new GetPersonAccountsHandler(db,new Rates()).Handle(new(1,prior.Year,prior.Month,ReferenceIsCollectionMonth:true),default);
        Check(people.Single().NetOwed==0 && people.Single().Items.Count==0,
            "An inactive person snapshot stays excluded instead of resurfacing as an unpaid historical account");
        var snapshot=await db.FixedIncome.SingleAsync(f=>f.ID==4);snapshot.Active=true;await db.SaveChangesAsync(default);
        people=await new GetPersonAccountsHandler(db,new Rates()).Handle(new(1,prior.Year,prior.Month,ReferenceIsCollectionMonth:true),default);
        Check(people.Single().NetOwed==6000.03m,"An active genuinely uncollected person snapshot remains pending");
        db.FixedExpense.RemoveRange(db.FixedExpense.Where(f=>f.ID==2 || f.ID==3));
        db.Add(new AccountInterestSetting{ID=1,AccountID=1,UserID=1,CreatedAt=interestMonth,InterestRate=.365m,Enabled=true,ApplyVat=true,ApplyStampTax=true});
        await db.SaveChangesAsync(default);
        await new AccountInterestService(db).RunAccrualAsync();
        Check(!db.FixedExpense.Any(f=>f.AccountID==1 && f.PaymentYearMonth==prior.ToString("yyyy-MM") && f.ID!=1),
            "Accrual does not regenerate historical tax siblings for a period already liquidated by a real linked transaction");
    }
    sealed class Rates:IDolarService{public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);public Task<decimal> GetDolarTarjetaAsync()=>Task.FromResult(1500m);}
}
