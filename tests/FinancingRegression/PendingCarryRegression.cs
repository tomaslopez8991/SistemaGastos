using Microsoft.EntityFrameworkCore;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
internal static class PendingCarryRegression
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
    public static async Task RunAsync(){
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);var prior=month.AddMonths(-1);
        var bank=new Account{ID=1,UserID=1,Name="Banco",Type=AccountType.Banco,Currency="ARS",Balance=10000};
        var card=new Account{ID=2,UserID=1,Name="VISA",Type=AccountType.TarjetaCredito,Currency="ARS",CreditCardFinancingAnnualRate=0,CreditCardStampTaxRate=0,CreditCardFinancingVatRate=0};
        db.AddRange(bank,card,new Category{ID=1,Type="Gasto",Name="Gasto"},new Category{ID=2,Type="Ingreso",Name="Ingreso"},
            new TmpTransaction{ID=1,UserID=1,AccountID=1,CategoryID=1,Amount=700,Currency="ARS",Description="Viejo pendiente",DateTransaction=prior.AddDays(1)},
            new TmpTransaction{ID=2,UserID=1,AccountID=1,CategoryID=2,Amount=200,Currency="ARS",Description="Ingreso viejo",DateTransaction=prior.AddDays(2)},
            new FixedExpense{ID=1,UserID=1,AccountID=1,CategoryID=1,Amount=400,Currency="ARS",Name="Pendiente del mes",Active=true,PaymentDay=1,StartDate=month},
            new FixedExpense{ID=2,UserID=1,AccountID=1,CategoryID=1,Amount=100,Currency="ARS",Name="Pagado viejo",Active=true,PaymentDay=3,StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),LastGeneratedDate=prior.AddDays(2)},
            new FixedExpense{ID=3,UserID=1,AccountID=1,CategoryID=1,CreditCardAccountID=2,Amount=500,Currency="ARS",Name="Resumen trasladado",Active=false,PaymentDay=5,StartDate=prior,PaymentYearMonth=prior.ToString("yyyy-MM"),RolledOverDate=month},
            new FixedIncome{ID=1,UserID=1,AccountID=1,CategoryID=2,Amount=300,ReceivedAmount=150,Currency="ARS",Name="Ingreso parcial",Active=true,ReceiptDay=4,StartDate=prior,CollectionYearMonth=prior.ToString("yyyy-MM")},
            new Transaction{ID=1,AccountID=1,CategoryID=1,Amount=100,FixedExpenseID=2,Date=prior.AddDays(2)},
            new Transaction{ID=2,AccountID=1,CategoryID=2,Amount=150,FixedIncomeID=1,Date=prior.AddDays(3)});
        await db.SaveChangesAsync(default);
        var pending=await OverdueProjectionHelper.LoadAsync(db,1,DateTime.Today,1500,default);
        Check(pending.Count==3 && pending.Where(i=>i.IsIncome).Sum(i=>i.Amount)==350 && pending.Where(i=>!i.IsIncome).Sum(i=>i.Amount)==700,
            "Prior pending plans and partially received income carry once; paid expenses and rolled card principal do not become another cash payment");
        var daily=new GetDailyBalancesHandler(db,new Rates(),new NoAccrual());
        var current=await daily.Handle(new(1,month.Year,month.Month,1),default);
        Check(current.Days.Last().Balance==9250 && bank.Balance==10000,
            $"Current month reserves old and current overdue obligations without changing the actual bank balance ({current.Days.Last().Balance})");
        var next=month.AddMonths(1);var future=await daily.Handle(new(1,next.Year,next.Month,1),default);
        Check(future.Days.Last().Balance==8350,
            $"Next month keeps prior reservation once and adds its own recurring expense and current card debt once ({future.Days.Last().Balance})");
        var monthly=await new GetProjectedBalancesHandler(db,new Rates()).Handle(new(1),default);
        Check(monthly.Single(m=>m.Key==month.ToString("yyyy-MM")).Balance==9250 && monthly.Single(m=>m.Key==next.ToString("yyyy-MM")).Balance==8350,
            "Daily and monthly balances agree on carry without adding old pending amounts every month");
        var history=await daily.Handle(new(1,prior.Year,prior.Month,1),default);
        Check(!history.Days.SelectMany(d=>d.Items).Any(i=>i.TcAccountId==2),"Historical rolled statements no longer appear as actionable pending payments");
        db.ProjectionScheduleOverride.Add(new(){UserID=1,SourceType="Omitido:Planificado",SourceID=1,YearMonth=prior.ToString("yyyy-MM"),OriginalDay=2,TargetDay=2});
        await db.SaveChangesAsync(default);
        var omitted=await daily.Handle(new(1,month.Year,month.Month,1),default);
        Check(omitted.Days.Last().Balance==9950,"An explicitly omitted old occurrence is removed from its carried financial reservation");
        var loan=new Loan{ID=1,UserID=1,AccountID=1,CategoryID=1,TotalInstallments=48,PaidInstallments=6,InstallmentAmount=50,Currency="ARS",Description="Préstamo",PaymentDay=12};
        var fixedLoan=new FixedExpense{ID=4,UserID=1,AccountID=1,CategoryID=1,Name="Préstamo",Amount=50,Currency="ARS",PaymentDay=12,StartDate=prior.AddDays(11),LastGeneratedDate=prior.AddDays(12),Active=true,Loan=loan};
        db.Add(fixedLoan);await db.SaveChangesAsync(default);
        Check(LoanProjectionHelper.InstallmentForMonth(fixedLoan,month.Year,month.Month)==7,
            "A legacy loan with paid installments and stale start date exposes the next unpaid installment in the correct month");
        var pay=new ProcessFixedExpensePaymentHandler(db,new NoAccrual());await pay.Handle(new(4,1,7),default);
        Check(loan.PaidInstallments==7 && LoanProjectionHelper.InstallmentForMonth(fixedLoan,next.Year,next.Month)==8 && db.Transaction.Single(t=>t.LoanID==1).LoanInstallmentNumber==7,
            "Paying the restored loan button settles the oldest unpaid installment once and advances the correct schedule");
        var lateLoan=new Loan{ID=2,UserID=1,AccountID=1,CategoryID=1,TotalInstallments=3,InstallmentAmount=25,Currency="ARS",Description="Atrasado",PaymentDay=5};
        var late=new FixedExpense{ID=5,UserID=1,AccountID=1,CategoryID=1,Name="Atrasado",Amount=25,Currency="ARS",PaymentDay=5,StartDate=prior.AddDays(4),Active=true,Loan=lateLoan};
        db.Add(late);await db.SaveChangesAsync(default);await pay.Handle(new(5,1,1),default);
        Check(LoanProjectionHelper.FirstPendingDate(late)==month.AddDays(4) && lateLoan.PaidInstallments==1,
            "A late loan payment does not skip another unpaid installment in the current month");
        db.Add(new FixedExpense{ID=6,UserID=1,AccountID=1,CategoryID=1,Name="Servicio atrasado",Amount=60,Currency="ARS",PaymentDay=6,StartDate=prior,Active=true});
        await db.SaveChangesAsync(default);
        await pay.Handle(new(6,1,OccurrenceDate:prior.AddDays(5)),default);
        var reloaded=await daily.Handle(new(1,month.Year,month.Month,1),default);
        var remainingCarry=await OverdueProjectionHelper.LoadAsync(db,1,DateTime.Today,1500,default);
        Check(!remainingCarry.Any(i=>i.SourceType=="GastoFijo" && i.SourceId==6)
            && reloaded.Days.SelectMany(d=>d.Items).Count(i=>i.SourceType=="GastoFijo" && i.SourceId==6)==1
            && db.Transaction.Single(t=>t.FixedExpenseID==6).Date.Date==DateTime.Today,
            $"Paying a prior-period expense clears only that occurrence (carry={remainingCarry.Count(i=>i.SourceType=="GastoFijo" && i.SourceId==6)}, current={reloaded.Days.SelectMany(d=>d.Items).Count(i=>i.SourceType=="GastoFijo" && i.SourceId==6)}, date={db.Transaction.Single(t=>t.FixedExpenseID==6).Date})");
        var duplicateRejected=false;
        try { await pay.Handle(new(6,1,OccurrenceDate:prior.AddDays(5)),default); } catch(InvalidOperationException) {duplicateRejected=true;}
        Check(duplicateRejected && db.Transaction.Count(t=>t.FixedExpenseID==6)==1,"A repeated old-occurrence payment cannot debit the bank twice");
        db.Add(new FixedIncome{ID=2,UserID=1,AccountID=1,CategoryID=2,Name="Ingreso atrasado",Amount=80,Currency="ARS",ReceiptDay=6,StartDate=prior,Active=true});
        await db.SaveChangesAsync(default);
        await new SistemaGastos.Application.Features.FixedIncome.Handlers.ProcessFixedIncomeReceiptHandler(db,new Rates()).Handle(new(2,1,OccurrenceDate:prior.AddDays(5)),default);
        reloaded=await daily.Handle(new(1,month.Year,month.Month,1),default);
        remainingCarry=await OverdueProjectionHelper.LoadAsync(db,1,DateTime.Today,1500,default);
        Check(!remainingCarry.Any(i=>i.SourceType=="IngresoFijo" && i.SourceId==2)
            && reloaded.Days.SelectMany(d=>d.Items).Count(i=>i.SourceType=="IngresoFijo" && i.SourceId==2)==1,
            "Collecting a prior-period income stops its carry without marking the current month's income as received");
        var expenseGrid=await new GetAllFixedExpensesHandler(db,new Rates(),new NoAccrual()).Handle(new(1,month.Year,month.Month),default);
        var incomeGrid=await new SistemaGastos.Application.Features.FixedIncome.Handlers.GetAllFixedIncomesHandler(db,new Rates()).Handle(new(1,month.Year,month.Month),default);
        Check(!expenseGrid.Single(e=>e.ID==6).AlreadyPaidThisMonth && !incomeGrid.Single(e=>e.ID==2).AlreadyReceivedThisMonth,
            "Expense and income grids keep the current recurrence pending after settling a prior month's occurrence");
    }
    sealed class Rates:IDolarService{public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);public Task<decimal> GetDolarTarjetaAsync()=>Task.FromResult(1500m);}
    sealed class NoAccrual:IAccountInterestService{public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;public Task<decimal> GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);}
}
