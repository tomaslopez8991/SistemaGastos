using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SistemaGastos.Application.Features.Debts;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class PersonalDebtRegression
{
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
    static async Task Reject(Func<Task> action,string name){try{await action();}catch(ArgumentException){Check(true,name);return;}throw new Exception(name);}
    public static async Task RunAsync()
    {
        var start=DateTime.Today.AddDays(-10);
        var bubu=new PersonalDebt{Principal=1000000,StartDate=new(2026,8,25),InterestMode=1,Rates=new(){new(){EffectiveFrom=new(2026,8,25),AnnualRate=23}}};
        Check(PersonalDebtCalculator.Balance(bubu,new(2026,11,7)).Interest==46630.14m && PersonalDebtCalculator.Balance(bubu,new(2026,11,7)).Total==1046630.14m,
            "Bubu 23 percent simple TNA from August 25 to November 7 yields 46630.14 without compounding");

        var d=new PersonalDebt{Principal=1000,StartDate=start,InterestMode=1,Rates=new(){new(){EffectiveFrom=start,AnnualRate=36.5m}}};
        Check(PersonalDebtCalculator.Balance(d,start).Total==1000 && PersonalDebtCalculator.Balance(d,DateTime.Today).Interest==10,"Debt simple TNA accrues exact elapsed days and excludes the cutoff day");
        d.Payments.Add(new(){Date=start.AddDays(5),Amount=105});
        var partial=PersonalDebtCalculator.Balance(d,DateTime.Today);
        Check(partial.Principal==900 && partial.Interest==4.5m && partial.Paid==105,"Partial repayment clears interest first and reduces the future interest base");
        d.Payments.Clear();d.InterestMode=2;
        Check(PersonalDebtCalculator.Balance(d,DateTime.Today).Interest==10.05m,"Daily compounding is explicit and differs from simple interest");
        d.InterestMode=1;d.Rates.Add(new(){EffectiveFrom=start.AddDays(5),AnnualRate=73});
        Check(PersonalDebtCalculator.Balance(d,DateTime.Today).Interest==15,"Dated rates apply only to their own historical interval");
        d.InterestMode=3;d.FixedInterest=50;d.Payments.Add(new(){Date=start,Amount=30});
        Check(PersonalDebtCalculator.Balance(d,DateTime.Today).Interest==20 && PersonalDebtCalculator.Balance(d,DateTime.Today).Principal==1000,"Fixed voluntary interest remains separate from capital");
        var flex=new PersonalDebt{Principal=1000,StartDate=start};
        var proposed=PersonalDebtCalculator.Recommend(flex,new[]{(DateTime.Today,1000m),(DateTime.Today.AddDays(1),200m),(DateTime.Today.AddDays(2),800m)},100);
        Check(proposed.Count==2 && proposed[0].Amount==100 && proposed[1].Amount==600 && proposed.All(p=>p.MinimumBalanceAfter>=100),"Recommendations preserve the buffer on every later day instead of spending today's temporary balance");
        Check(PersonalDebtCalculator.Recommend(flex,new[]{(DateTime.Today,-100m)},0).Count==0,"No recommended payment is invented when the account has no available margin");
        var negative=PersonalDebtCalculator.Recommend(new(){Principal=1000000,StartDate=start},
            new[]{(DateTime.Today,-1800000m),(DateTime.Today.AddDays(1),-1950000m)},-2000000);
        Check(negative.Sum(p=>p.Amount)==50000 && negative.All(p=>p.MinimumBalanceAfter>=-2000000),
            "A negative account floor allows using overdraft while protecting every projected day");

        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var bank=new Account{ID=1,UserID=1,Name="Banco",Currency="ARS",Type=AccountType.Banco,Balance=10000};
        var source=new Transaction{ID=1,Account=bank,CategoryID=1,Amount=500,Date=start,Description="Préstamo de amigo"};
        db.AddRange(new Login{ID=1},new Login{ID=2},bank,new Account{ID=2,UserID=2,Name="Ajena",Currency="ARS",Type=AccountType.Banco,Balance=10000},new Category{ID=1,Name="Ingreso",Type="Ingreso"},source);
        await db.SaveChangesAsync(default);
        var services=new ServiceCollection();services.AddLogging();services.AddMediatR(cfg=>cfg.RegisterServicesFromAssembly(typeof(GetDebtsQuery).Assembly));
        services.AddSingleton<IApplicationDbContext>(db);services.AddSingleton<IDolarService>(new Rates());services.AddSingleton<IAccountInterestService>(new NoAccrual());
        using var provider=services.BuildServiceProvider();var mediator=provider.GetRequiredService<IMediator>();var service=new PersonalDebtService(db,mediator);
        var input=new DebtInput{Creditor="Amigo",Principal=500,StartDate=start,OriginTransactionID=1,AccountID=1,SafetyBuffer=100};
        var id=await service.Save(1,input,default);
        Check(source.Amount==500 && source.Date==start && source.Description=="Préstamo de amigo" && bank.Balance==10000 && db.Transaction.Count()==1,"Linking an original receipt creates only an independent debt without modifying the transaction or balance");
        await Reject(()=>service.Save(1,new(){Creditor="Duplicada",Principal=500,StartDate=start,OriginTransactionID=1,AccountID=1},default),"An original receipt cannot be linked twice");
        await Reject(()=>service.Load(2,id,default),"Another user cannot access the debt");
        await service.Plan(1,id,null,DateTime.Today.AddDays(1),100,1,false,default);
        var plan=(await service.Load(1,id,default)).Plans.Single();
        var calendar=await new GetDailyBalancesHandler(db,new Rates(),new NoAccrual()).Handle(new(1,plan.Date.Year,plan.Date.Month,1),default);
        Check(calendar.Days.SelectMany(x=>x.Items).Any(x=>x.SourceType=="Deuda" && x.Amount==100 && x.FundingAccountId==1),"Pending debt repayment is included once in the correct calendar account");
        var monthly=await new GetProjectedBalancesHandler(db,new Rates()).Handle(new(1),default);
        Check(monthly.Single(x=>x.Year==plan.Date.Year && x.Month==plan.Date.Month).Expense==100,"Monthly projection includes pending debt repayments consistently with calendar");
        var payment=new DebtPaymentInput{DebtID=id,AccountID=1,Date=DateTime.Today,Amount=100,PlanID=plan.ID,RequestKey=Guid.NewGuid()};
        await service.Pay(1,payment,default);await service.Pay(1,payment,default);
        var debt=await service.Load(1,id,default);
        Check(bank.Balance==9900 && debt.Payments.Count==1 && plan.Completed && db.Transaction.Count()==2 && debt.Payments.Single().TransactionID!=1,"Actual repayment creates one new cash movement, completes its plan and handles duplicate submission once");
        Check(PersonalDebtCalculator.Balance(debt,DateTime.Today).Total==400 && source.Amount==500 && source.Description=="Préstamo de amigo","Repayment reduces the independent debt while the original receipt remains intact");
        await Reject(()=>service.Pay(1,new(){DebtID=id,AccountID=1,Date=DateTime.Today,Amount=401,RequestKey=Guid.NewGuid()},default),"A repayment cannot exceed the debt balance");
        await Reject(()=>service.Pay(1,new(){DebtID=id,AccountID=2,Date=DateTime.Today,Amount=1,RequestKey=Guid.NewGuid()},default),"A repayment cannot debit another user's account");
        await Reject(()=>service.Pay(1,new(){DebtID=id,AccountID=1,Date=DateTime.Today,Amount=1,PlanID=plan.ID,RequestKey=Guid.NewGuid()},default),"A completed plan cannot be paid twice under another request key");
        var suggestion=await service.Recommend(1,id,1,100,7,default);
        Check(suggestion.Payments.Sum(p=>p.Amount)==400 && suggestion.RemainingAtEnd==0,"Recommendation uses actual projected cash and the debt's remaining balance");
        await service.Accept(1,id,1,100,7,suggestion.Token,default);
        Check((await service.Load(1,id,default)).Plans.Count(p=>!p.Completed)==1,"Accepting a suggestion stores an independent planned repayment");
        await Reject(()=>service.Accept(1,id,1,100,7,suggestion.Token,default),"An old recommendation cannot replace newer changes without recalculation");
        var pending=(await service.Load(1,id,default)).Plans.Single(p=>!p.Completed);
        await service.Pay(1,new(){DebtID=id,AccountID=1,Date=DateTime.Today,Amount=50,PlanID=pending.ID,RequestKey=Guid.NewGuid()},default);
        Check((await service.Load(1,id,default)).Plans.Where(p=>!p.Completed).Sum(p=>p.Amount)==350,
            "A partial payment of a planned repayment preserves the unpaid remainder as a new pending plan");
        db.Transaction.Remove(source);await db.SaveChangesAsync(default);
        var afterDelete=await service.Load(1,id,default);
        await service.Save(1,new(){ID=id,Creditor="Amigo",Principal=500,StartDate=start,OriginTransactionID=1,AccountID=1,SafetyBuffer=100,Archived=true},default);
        Check(afterDelete.Archived && afterDelete.OriginDescription=="Préstamo de amigo" && afterDelete.Payments.Count==2,
            "The independent debt preserves its source snapshot and payment history even if the original receipt is later removed");
        await Reject(()=>service.Save(1,new(){Creditor="Sin descubierto",Principal=1000,StartDate=start,AccountID=1,SafetyBuffer=-1},default),
            "Negative recommendation floors are rejected on accounts without an enabled overdraft");
        db.AccountInterestSetting.Add(new(){AccountID=1,UserID=1,Enabled=true,CreatedAt=DateTime.Today,InterestRate=1.55m,ApplyVat=true});
        bank.Balance=-1000000;await db.SaveChangesAsync(default);
        var overdraftDebt=await service.Save(1,new(){Creditor="Con descubierto",Principal=1000000,StartDate=start,AccountID=1,SafetyBuffer=-2000000},default);
        var safe=await service.Recommend(1,overdraftDebt,1,-2000000,45,default);
        Check(safe.Payments.Count>0 && safe.Payments.All(p=>p.MinimumBalanceAfter>=-2000000) && safe.Notice.Contains("costo adicional"),
            "Overdraft recommendations are reprojected and reduced to include additional overdraft interest and taxes");
        await Reject(()=>service.Recommend(1,overdraftDebt,1,-2000000.01m,7,default),
            "A recommendation cannot request a floor below the configured two-million overdraft limit");
        Check(db.PersonalDebtPlan.Where(p=>p.PersonalDebtID==overdraftDebt).Count()==0 && bank.Balance==-1000000,
            "Reprojecting a recommendation does not save simulated payments or move real account balances");


    }
    sealed class Rates:IDolarService{public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);public Task<decimal> GetDolarTarjetaAsync()=>throw new Exception();}
    sealed class NoAccrual:IAccountInterestService{
        public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);
    }
}
