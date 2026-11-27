using MediatR;
using Microsoft.Extensions.DependencyInjection;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.FixedIncome.Handlers;
using SistemaGastos.Application.Features.FixedIncome.Commands;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Data;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.TmpTransactions.Commands;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
internal static class CalendarRetentionRegression
{
    static void Check(bool value,string text){if(!value)throw new Exception(text);Console.WriteLine("PASS "+text);}
    public static async Task RunAsync()
    {
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var yesterday=DateTime.Today.AddDays(-1);var month=new DateTime(yesterday.Year,yesterday.Month,1);
        var bank=new Account{ID=1,UserID=1,Name="Banco",Type=AccountType.Banco,Currency="ARS",Balance=10000};
        db.AddRange(new Login{ID=1},bank,new Category{ID=1,Name="Gasto",Type="Gasto"},new Category{ID=2,Name="Ingreso",Type="Ingreso"},
            new TmpTransaction{ID=1,UserID=1,AccountID=1,CategoryID=1,DateTransaction=yesterday,Amount=100,Currency="ARS",Description="Gasto pendiente"},
            new TmpTransaction{ID=2,UserID=1,AccountID=1,CategoryID=2,DateTransaction=yesterday,Amount=200,Currency="ARS",Description="Ingreso pendiente"},
            new FixedExpense{ID=1,UserID=1,AccountID=1,CategoryID=1,Name="Servicio pendiente",Amount=300,Currency="ARS",PaymentDay=yesterday.Day,Active=true,StartDate=month},
            new FixedExpense{ID=2,UserID=1,AccountID=1,CategoryID=1,Name="Servicio pagado",Amount=500,Currency="ARS",PaymentDay=yesterday.Day,Active=true,StartDate=month},
            new FixedIncome{ID=1,UserID=1,AccountID=1,CategoryID=2,Name="Ingreso fijo pendiente",Amount=400,Currency="ARS",ReceiptDay=yesterday.Day,Active=true,StartDate=month},
            new Transaction{ID=10,AccountID=1,CategoryID=2,Amount=700,Date=yesterday,Description="Cobro realizado"},
            new Transaction{ID=11,AccountID=1,CategoryID=1,Amount=500,Date=yesterday,FixedExpenseID=2,Description="Pago realizado"});
        await db.SaveChangesAsync(default);
        var handler=new GetDailyBalancesHandler(db,new Rates(),new NoAccrual());
        var calendar=await handler.Handle(new(1,yesterday.Year,yesterday.Month,1),default);
        var day=calendar.Days.Single(d=>d.Day==yesterday.Day);
        Check(day.Items.Count(i=>i.IsOverdue)==4 && day.Items.Where(i=>i.IsOverdue).All(i=>i.Day==yesterday.Day),
            "Yesterday's manual and recurring income/expenses remain on their original date as overdue pending items");
        Check(day.Items.Count(i=>i.IsRecorded)==2 && day.Items.Where(i=>i.IsRecorded).All(i=>!i.CanReschedule && !i.IsOverdue)
            && !day.Items.Any(i=>i.SourceType=="GastoFijo" && i.SourceId==2),
            "Actual receipts and payments remain as recorded history without duplicating a paid recurring expense");
        Check(day.Income==700 && day.Expense==500 && bank.Balance==10000 && db.Transaction.Count()==2 && db.TmpTransaction.Count()==2,
            "Historical day totals include actual cash only and retaining overdue items never mutates stored movements");
        if(yesterday.Month==DateTime.Today.Month){
            Check(calendar.Days.Last().Balance==10200,"Overdue pending cash is reserved once from today while real historical balances remain unchanged");
            await new RescheduleProjectionItemHandler(db).Handle(new(1,"Planificado",1,DateTime.Today.Year,DateTime.Today.Month,yesterday.Day,DateTime.Today.Day,false),default);
            var moved=await handler.Handle(new(1,DateTime.Today.Year,DateTime.Today.Month,1),default);
            Check(!moved.Days.Single(d=>d.Day==yesterday.Day).Items.Any(i=>i.SourceType=="Planificado"&&i.SourceId==1)
                && moved.Days.Single(d=>d.Day==DateTime.Today.Day).Items.Any(i=>i.SourceType=="Planificado"&&i.SourceId==1&&!i.IsOverdue)
                && moved.Days.Last().Balance==10200,
                "Rescheduling an overdue pending item moves its trace and includes its amount in the future projection once");
        }
        var historicMonth=month.AddMonths(-1);var historicDay=historicMonth.AddDays(2);
        db.TmpTransaction.Add(new(){ID=3,UserID=1,AccountID=1,CategoryID=1,DateTransaction=historicDay,Amount=125,Currency="ARS",Description="Pendiente anterior"});
        await db.SaveChangesAsync(default);
        var historic=await handler.Handle(new(1,historicMonth.Year,historicMonth.Month,1),default);
        Check(historic.Days.SelectMany(d=>d.Items).Any(i=>i.SourceType=="Planificado"&&i.SourceId==3&&i.IsOverdue),
            "A pending movement remains traceable when consulting a previous month");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<SistemaGastos.Application.Interfaces.IApplicationDbContext>(db);
        services.AddSingleton<IDolarService>(new Rates());
        services.AddSingleton<IAccountInterestService>(new NoAccrual());
        services.AddMediatR(c => c.RegisterServicesFromAssemblyContaining<DismissCalendarItemHandler>());
        using var provider = services.BuildServiceProvider();
        var sender = provider.GetRequiredService<ISender>();
        var dismiss = new DismissCalendarItemCommand(1,"GastoFijo",1,yesterday.Year,yesterday.Month,yesterday.Day);
        Check(await sender.Send(dismiss) && await sender.Send(dismiss),
            "An overdue occurrence can be dismissed idempotently without deleting its recurring source");
        var hidden = await handler.Handle(new(1,yesterday.Year,yesterday.Month,1),default);
        Check(!hidden.Days.SelectMany(d=>d.Items).Any(i=>i.SourceType=="GastoFijo" && i.SourceId==1)
            && hidden.Days.SelectMany(d=>d.Items).Any(i=>i.IsRecorded && i.SourceId==11)
            && db.FixedExpense.Count()==2 && db.Transaction.Count()==2,
            "Dismissal hides only the selected pending occurrence and preserves actual payments and definitions");
        var next = month.AddMonths(1);
        var following = await handler.Handle(new(1,next.Year,next.Month,1),default);
        Check(following.Days.SelectMany(d=>d.Items).Any(i=>i.SourceType=="GastoFijo" && i.SourceId==1),
            "Dismissing a pending occurrence does not hide the recurring expense in another month");
        Check(!await sender.Send(dismiss with{UserID=2})
            && !await sender.Send(dismiss with{SourceID=2})
            && !await sender.Send(dismiss with{SourceType="Transaccion",SourceID=11})
            && !await sender.Send(dismiss with{Year=DateTime.Today.Year,Month=DateTime.Today.Month,Day=DateTime.Today.Day}),
            "Dismissal rejects another owner, paid or recorded entries and today's occurrences");
        Check(await sender.Send(new DismissCalendarItemCommand(1,"IngresoFijo",1,yesterday.Year,yesterday.Month,yesterday.Day)),
            "An overdue income can be omitted independently of the expense");
        var key=DateTime.Today.ToString("yyyy-MM");
        db.ProjectionScheduleOverride.AddRange(
            new ProjectionScheduleOverride{UserID=1,SourceType="GastoFijo",SourceID=1,YearMonth=key,OriginalDay=0,Amount=325},
            new ProjectionScheduleOverride{UserID=1,SourceType="IngresoFijo",SourceID=1,YearMonth=key,OriginalDay=0,Amount=425});
        await db.SaveChangesAsync(default);
        var paid=await new ProcessFixedExpensePaymentHandler(db,new NoAccrual()).Handle(new(1,1),default);
        var received=await new ProcessFixedIncomeReceiptHandler(db,new Rates()).Handle(new(1,1),default);
        Check(paid.Amount==325 && received.Amount==425 && db.Transaction.Count()==4,
            "Pending payment and receipt use their monthly overrides and record exactly one real movement each");
    }
    sealed class Rates:IDolarService{public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);public Task<decimal> GetDolarTarjetaAsync()=>throw new Exception();}
    sealed class NoAccrual:IAccountInterestService{public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;public Task<decimal> GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);}
}
