using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.TmpTransactions.Handlers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
internal static class CardProjectionPolicyRegression
{
 public static async Task RunAsync(){
  await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false)).Options);
  var m=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);
  var card=new Account{ID=2,UserID=1,Name="Visa",Currency="ARS",Type=AccountType.TarjetaCredito,DueDay=28,ClosingDay=1,DueMonthOffset=1,
   CreditCardFinancingAnnualRate=0,CreditCardFinancingVatRate=0,CreditCardStampTaxRate=0,TcProjectionMode=TcProjectionMode.Total,TcDistributionStrategy=TcDistributionStrategy.LumpSumBeforeDueDate,
   CreditCardConfiguration=new(){UseComponentMinimum=true,FinancingLimit=100000}};
  db.AddRange(new Login{ID=1},new Account{ID=1,UserID=1,Name="Banco",Currency="ARS",Type=AccountType.Banco,Balance=10000},card,
   new Category{ID=1,Name="TC",Type="Gasto"},new FixedExpense{ID=1,UserID=1,AccountID=1,CategoryID=1,CreditCardAccountID=2,Currency="ARS",Active=true,
    Amount=1000,StatementPurchases=1000,PaymentDay=DateTime.DaysInMonth(m.Year,m.Month),PaymentYearMonth=m.ToString("yyyy-MM"),
    StatementDueDate=m.AddMonths(1).AddDays(-1),StatementClosingDate=m.AddDays(-1),StatementMinimumPayment=50},
   new CreditCardTransaction{ID=1,Account=card,CategoryID=1,Amount=100,Fixed=true,Installments=1,TransactionDate=m.AddMonths(-1).AddDays(14)},
   new CreditCardProjectionScenario{UserID=1,AccountID=2,YearMonth=m.AddMonths(2).ToString("yyyy-MM"),Mode=TcProjectionMode.Total,DistributionStrategy=TcDistributionStrategy.Daily});
  await db.SaveChangesAsync(default);
  var handler=new GetDailyBalancesHandler(db,new Rates(),new NoAccrual());
  var next=await handler.Handle(new(1,m.AddMonths(1).Year,m.AddMonths(1).Month,1),default);
  var third=await handler.Handle(new(1,m.AddMonths(2).Year,m.AddMonths(2).Month,1),default);
  var nextItems=next.Days.SelectMany(d=>d.Items).Where(i=>i.TcAccountId==2).ToList();
  var thirdItems=third.Days.SelectMany(d=>d.Items).Where(i=>i.TcAccountId==2).ToList();
  if(nextItems.Sum(i=>i.Amount)!=100 || nextItems.Any(i=>i.TcAutomaticMinimumProjection))throw new Exception("Next month must retain total payment settings");
  Console.WriteLine("PASS Next calendar month retains its configured total while new purchases remain independent of old statement");
  if(thirdItems.Count!=1 || thirdItems[0].Amount!=4 || thirdItems[0].TcTotalAmount!=100 || !thirdItems[0].TcAutomaticMinimumProjection)
   throw new Exception("Third month must show one minimum event and only keep the full balance as detail metadata");
  Console.WriteLine("PASS Third calendar month displays one minimum event without duplicate daily/total cashflow");
  var monthly=await new GetProjectedBalancesHandler(db,new Rates()).Handle(new(1),default);
  if(monthly.Single(x=>x.Year==m.AddMonths(2).Year && x.Month==m.AddMonths(2).Month).PendingInstallments!=4)throw new Exception("Calendar/monthly minimum diverge");
  Console.WriteLine("PASS Daily and monthly projections agree on third-month minimum and financed remainder");
 }
 sealed class Rates:IDolarService {public Task<decimal>GetDolarBolsaAsync()=>Task.FromResult(1500m);public Task<decimal>GetDolarTarjetaAsync()=>throw new Exception();}
 sealed class NoAccrual:IAccountInterestService{public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;public Task<decimal>GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);}
}
