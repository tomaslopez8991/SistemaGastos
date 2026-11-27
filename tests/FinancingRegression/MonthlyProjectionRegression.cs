using Microsoft.EntityFrameworkCore;
using SistemaGastos.Data;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedIncome.Commands;
using SistemaGastos.Application.Features.FixedIncome.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class MonthlyProjectionRegression
{
    static void Check(bool ok,string name) { if(!ok) throw new Exception(name); Console.WriteLine("PASS "+name); }
    public static async Task RunAsync()
    {
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1).AddMonths(1);
        var next=month.AddMonths(1);
        var login=new Login{ID=1};
        var bank=new Account{ID=1,UserID=1,Login=login,Name="Banco",Currency="ARS",Type=AccountType.Banco,Balance=10000};
        var expense=new FixedExpense{ID=1,UserID=1,Account=bank,CategoryID=1,Name="Servicio",Amount=100,Currency="ARS",PaymentDay=10,Active=true};
        var income=new FixedIncome{ID=1,UserID=1,Account=bank,CategoryID=2,Name="Sueldo",Amount=500,Currency="ARS",ReceiptDay=12,Active=true};
        db.AddRange(login,bank,new Category{ID=1,Name="Gastos",Type="Gasto"},new Category{ID=2,Name="Ingresos",Type="Ingreso"},expense,income);
        await db.SaveChangesAsync(default);
        var move=new RescheduleProjectionItemHandler(db);
        await move.Handle(new(1,"GastoFijo",1,month.Year,month.Month,10,20,false),default);
        await move.Handle(new(1,"IngresoFijo",1,month.Year,month.Month,12,22,false),default);
        var rates=new Rates(); var accrual=new NoAccrual();
        var eg=new GetAllFixedExpensesHandler(db,rates,accrual);
        var ig=new GetAllFixedIncomesHandler(db,rates);
        Check((await eg.Handle(new(1,month.Year,month.Month),default)).Single().PaymentDay==20 && (await ig.Handle(new(1,month.Year,month.Month),default)).Single().ReceiptDay==22,"Dragging expense and income updates their month grids");
        await new UpdateFixedExpenseHandler(db).Handle(new(){ID=1,UserID=1,Year=month.Year,Month=month.Month,Name="Servicio",Amount=175,Currency="ARS",PaymentDay=23,AccountID=1,CategoryID=1},default);
        await new UpdateFixedIncomeHandler(db).Handle(new(){ID=1,UserID=1,Year=month.Year,Month=month.Month,Name="Sueldo",Amount=650,Currency="ARS",ReceiptDay=24,AccountID=1,CategoryID=2},default);
        var e=(await eg.Handle(new(1,month.Year,month.Month),default)).Single();
        var i=(await ig.Handle(new(1,month.Year,month.Month),default)).Single();
        Check(e.Amount==175 && e.PaymentDay==23 && i.Amount==650 && i.ReceiptDay==24,"Monthly edits replace both amount and previously dragged date");
        var calendar=await new GetDailyBalancesHandler(db,rates,accrual).Handle(new(1,month.Year,month.Month),default);
        Check(calendar.Days.Single(d=>DateTime.Parse(d.Date).Day==23).Items.Any(x=>x.SourceType=="GastoFijo" && x.Amount==175) && calendar.Days.Single(d=>DateTime.Parse(d.Date).Day==24).Items.Any(x=>x.SourceType=="IngresoFijo" && x.Amount==650),"Calendar uses the same edited monthly amounts and dates as grids");
        var totals=await new GetProjectedBalancesHandler(db,rates).Handle(new(1),default);
        Check(totals.Single(x=>x.Year==month.Year && x.Month==month.Month).FixedExpenses==175
            && totals.Single(x=>x.Year==month.Year && x.Month==month.Month).Income==650,
            "Monthly balance uses the edited amounts consistently with calendar and grids");
        var en=(await eg.Handle(new(1,next.Year,next.Month),default)).Single();
        var ins=(await ig.Handle(new(1,next.Year,next.Month),default)).Single();
        Check(en.Amount==100 && en.PaymentDay==10 && ins.Amount==500 && ins.ReceiptDay==12 && expense.Amount==100 && income.Amount==500,"Other months and recurring template retain their original amounts and dates");
        await move.Handle(new(1,"GastoFijo",1,month.Year,month.Month,10,10,false),default);
        Check((await eg.Handle(new(1,month.Year,month.Month),default)).Single().Amount==175 && (await eg.Handle(new(1,month.Year,month.Month),default)).Single().PaymentDay==10,"Returning a dragged item to its base day preserves its monthly amount");
        Check(!(await move.Handle(new(2,"GastoFijo",1,month.Year,month.Month,10,20,false),default)),"Another user cannot reschedule the record");
        var today=DateTime.Today;
        await SistemaGastos.Application.Helpers.MonthlyProjectionHelper.SaveAsync(db,1,"GastoFijo",1,today.Year,today.Month,10,10,250,default);
        await SistemaGastos.Application.Helpers.MonthlyProjectionHelper.SaveAsync(db,1,"IngresoFijo",1,today.Year,today.Month,12,12,750,default);
        await db.SaveChangesAsync(default);
        var paid=await new ProcessFixedExpensePaymentHandler(db,accrual).Handle(new(1,1),default);
        var received=await new ProcessFixedIncomeReceiptHandler(db,rates).Handle(new(1,1),default);
        Check(paid.Amount==250 && received.Amount==750 && bank.Balance==10500 && expense.Amount==100 && income.Amount==500,
            "Real payment and receipt use the monthly amount without modifying the recurring template");
    }
    sealed class Rates:IDolarService { public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m); public Task<decimal> GetDolarTarjetaAsync()=>throw new Exception(); }
    sealed class NoAccrual:IAccountInterestService {
        public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);
    }
}
