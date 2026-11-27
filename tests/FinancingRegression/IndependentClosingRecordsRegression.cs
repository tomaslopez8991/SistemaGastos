using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Features.Persons.Handlers;
using SistemaGastos.Application.Features.Transactions.Handlers;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
internal static class IndependentClosingRecordsRegression
{
    private sealed class SecurityCurrentUser : ICurrentUserService { public int? UserId => 4; public string? Username => "test"; public bool IsAuthenticated => true; public bool IsAdmin => false; }
    private static void Check(bool value,string name)
    { if(!value)throw new Exception(name);Console.WriteLine("PASS "+name); }
    public static async Task RunAsync()
    {
        await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(),o=>o.EnableNullChecks(false))
            .ConfigureWarnings(w=>w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var month=new DateTime(DateTime.Today.Year,DateTime.Today.Month,1);var due=month.AddMonths(1);
        var login=new Login{ID=4};
        var bank=new Account{ID=1,UserID=4,Login=login,Name="Banco",Currency="ARS",Type=AccountType.Banco,Balance=1000};
        var card=new Account{ID=12,UserID=4,Login=login,Currency="ARS",Type=AccountType.TarjetaCredito,Name="Visa",ClosingDay=1,DueDay=11,DueMonthOffset=1,TcDistributionStrategy=TcDistributionStrategy.LumpSumBeforeDueDate,Balance=-1000};
        var person=new Person{ID=1,UserID=4,Name="Angela",Active=true,CollectionDay=4};
        var category=new Category{ID=1,Type="Gasto",Name="Tarjeta de crédito"};
        var bill=new FixedExpense{ID=56,UserID=4,AccountID=1,CategoryID=1,CreditCardAccountID=12,Active=true,Currency="ARS",
            Name="Resumen Visa",Amount=1000,StatementPurchases=667,FinancedPrincipal=200,FinancingInterest=100,FinancingVat=21,FinancingStampTax=12,
            StatementClosingDate=month,StatementDueDate=due.AddDays(10),PaymentDay=11,PaymentYearMonth=due.ToString("yyyy-MM"),
            StatementMinimumPayment=100,StatementMinimumEstimatedPercentage=10};
        var receivable=new FixedIncome{ID=27,UserID=4,AccountID=1,CategoryID=2,PersonID=1,Active=true,Name="Cuenta de Angela",
            Amount=400,PersonDiscountGrossAmount=400,StatementClosingDate=month,StatementYearMonth=month.ToString("yyyy-MM"),
            CollectionYearMonth=due.ToString("yyyy-MM"),ReceiptDay=4};
        db.AddRange(login,bank,card,person,category,new Category{ID=2,Type="Ingreso",Name="Cobros"},bill,receivable,
            new CreditCardTransaction{ID=1,Account=card,Category=category,Amount=600,TransactionDate=month},
            new CreditCardTransaction{ID=2,Account=card,Category=category,Amount=400,TransactionDate=month,
                SharedWith=new List<CreditCardTransactionPerson>{new(){Person=person,PersonID=1,Percentage=100}}});
        await db.SaveChangesAsync(default);
        var update=new UpdateFixedExpenseHandler(db);
        Check(await update.Handle(new UpdateFixedExpenseCommand{ID=56,UserID=4,Name="Resumen banco",Amount=1200,Currency="ARS",
            AccountID=1,CategoryID=1,PaymentDay=11},default) && bill.Amount==1200 && bill.StatementMinimumPayment==120,
            "Generated card bill is editable and its estimated minimum follows the corrected total");
        var reprojected=CreditCardProjectionHelper.ReprojectExistingStatement(card,bill,due,
            new(new FixedExpense{Amount=999999,PaymentYearMonth=month.ToString("yyyy-MM"),PaymentDay=1},[]),0);
        Check(reprojected.Amount==1200 && CreditCardProjectionHelper.HasManualStatementAmount(bill)
            && await db.FixedExpenseHistory.CountAsync()==1,"Calendar reprojection preserves an explicitly corrected bill and its history");
        var legacyEdited=new FixedExpense{Amount=1200,StatementConsolidationDetails=bill.StatementConsolidationDetails};
        CreditCardClosingHelper.Consolidate(card,legacyEdited,month,due.AddDays(10),99999,null,[],0);
        Check(legacyEdited.Amount==1200 && legacyEdited.StatementClosingDate==month,
            "Closing an older manually corrected record cannot replace its edited amount");
        Check(await new DeleteTransactionsHandler(db, new SecurityCurrentUser()).Handle(new(new List<long>{1,2}),default)
            && await db.CreditCardTransaction.CountAsync()==0 && await db.FixedExpense.CountAsync()==1 && await db.FixedIncome.CountAsync()==1,
            "Deleting the old card consumption rows leaves independent payment and receivable records intact");
        var rates=new Rates();
        await new SyncCreditCardFixedExpensesHandler(db,rates).Handle(new(4,month.Year,month.Month),default);
        Check(bill.Amount==1200 && receivable.Amount==400,"Refreshing after deleting consumption cannot empty or replace closed records");
        var handler=new GetPersonAccountsHandler(db,rates);
        var byStatement=(await handler.Handle(new(4,month.Year,month.Month),default)).Single();
        var byCollection=(await handler.Handle(new(4,due.Year,due.Month,ReferenceIsCollectionMonth:true),default)).Single();
        Check(byStatement.NetOwed==400 && byCollection.NetOwed==400 && byCollection.StatementYearMonth==month.ToString("yyyy-MM")
            && byStatement.CollectionYearMonth==due.ToString("yyyy-MM"),
            "Both statement and collection month lookups retain frozen periods after every card row is deleted");
        var calendar=await new SistemaGastos.Application.Features.TmpTransactions.Handlers.GetDailyBalancesHandler(db,rates,new NoAccrual())
            .Handle(new(4,due.Year,due.Month),default);
        Check(calendar.Days.SelectMany(d=>d.Items).Where(i=>i.TcAccountId==12).Sum(i=>i.Amount)==1200
            && calendar.Days.SelectMany(d=>d.Items).Where(i=>i.SourceType=="Personas" && i.SourceId==1).Sum(i=>i.Amount)==400,
            "Calendar retains the edited bill and independent receivable after clearing card consumption");
        Check(await new RegisterPersonPaymentHandler(db,rates).Handle(new(1,4,1,100,CollectionYearMonth:due.ToString("yyyy-MM")),default),
            "An independent receivable can still be collected after deleting card consumption");
        var remaining=(await handler.Handle(new(4,due.Year,due.Month,ReferenceIsCollectionMonth:true),default)).Single();
        Check(remaining.NetOwed==300 && bank.Balance==1100 && await db.CreditCardTransaction.CountAsync()==0,
            "Receivable collection applies to its own record and does not recreate card consumption");
    }
    private sealed class NoAccrual:IAccountInterestService
    {
        public Task RunAccrualAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task RecalculateAsync(int id,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<decimal> GetTotalAccruedInterestAsync(int id,CancellationToken ct=default)=>Task.FromResult(0m);
    }
    private sealed class Rates:IDolarService
    {
        public Task<decimal> GetDolarBolsaAsync()=>Task.FromResult(1500m);
        public Task<decimal> GetDolarTarjetaAsync()=>throw new Exception("No tax conversion");
    }
}
