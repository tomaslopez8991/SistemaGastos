using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using System.Globalization;
namespace SistemaGastos.Application.Helpers;

// Prior-month obligations are reserved once today, not once again in every future month.
public static class OverdueProjectionHelper
{
    public static async Task EnsureUnmanagedAsync(IApplicationDbContext db,int user,string type,long id,DateTime? date,CancellationToken ct)
    {
        if (!date.HasValue) return;
        if(date.Value.Year < 1900)throw new InvalidOperationException("La fecha del movimiento no es válida.");
        var key=date.Value.ToString("yyyy-MM");var day=date.Value.Day;var managed="Gestionado:"+type;
        if(await db.ProjectionScheduleOverride.AnyAsync(o=>o.UserID==user && o.SourceType==managed && o.SourceID==id && o.YearMonth==key && o.OriginalDay==day,ct))
            throw new InvalidOperationException("Este pendiente ya fue gestionado. Actualizá el calendario.");
    }
    public static ProjectionScheduleOverride? MarkManaged(IApplicationDbContext db,int user,string type,long id,DateTime? date)
    {
        if(!date.HasValue)return null;
        // Gestionado rows link Amount to Transaction.ID; other override types retain their monetary meaning.
        var row = new ProjectionScheduleOverride {UserID=user,SourceType="Gestionado:"+type,
            SourceID=id,YearMonth=date.Value.ToString("yyyy-MM"),OriginalDay=date.Value.Day,TargetDay=date.Value.Day};
        db.ProjectionScheduleOverride.Add(row); return row;
    }
    public static async Task<List<DailyBalanceItemDto>> LoadAsync(IApplicationDbContext db, int user, DateTime today, decimal mep, CancellationToken ct)
    {
        var month = new DateTime(today.Year,today.Month,1);
        var rows = await db.ProjectionScheduleOverride.AsNoTracking().Where(o=>o.UserID==user).ToListAsync(ct);
        var payments = await db.Transaction.AsNoTracking().Where(t=>t.Account.UserID==user
            && (t.FixedExpenseID.HasValue || t.FixedIncomeID.HasValue)).ToListAsync(ct);
        var cardPayments = await db.CreditCardTransaction.AsNoTracking().Where(t=>t.Account.UserID==user && t.FixedExpenseID.HasValue).ToListAsync(ct);
        var expenses = await db.FixedExpense.AsNoTracking().Include(f=>f.Account).Include(f=>f.Loan)
            .Where(f=>f.UserID==user && f.Active && !f.CreditCardAccountID.HasValue).ToListAsync(ct);
        var incomes = await db.FixedIncome.AsNoTracking().Include(f=>f.Account).Include(f=>f.Person)
            .Where(f=>f.UserID==user && f.Active).ToListAsync(ct);
        var manual = await db.TmpTransaction.AsNoTracking().Include(t=>t.Account).Include(t=>t.Category).Include(t=>t.Loan)
            .Where(t=>t.UserID==user && t.DateTransaction.HasValue && t.DateTransaction.Value<month).ToListAsync(ct);
        var settledInterestPeriods=await InterestExpenseHelper.SettledPeriodsAsync(db,user,ct);
        var result=new List<DailyBalanceItemDto>();
        bool PaidIn(Transaction t,string type,long id,DateTime period) {
            var managed=rows.FirstOrDefault(o=>o.SourceType=="Gestionado:"+type && o.SourceID==id && o.Amount==t.ID);
            return managed!=null?managed.YearMonth==period.ToString("yyyy-MM"):t.Date.Year==period.Year && t.Date.Month==period.Month;
        }
        void Add(string type,long id,DateTime period,int day,decimal amount,bool income,string name,Account? account,string currency,
            int? end=null,string? excluded=null,Loan? loan=null,int? ordinal=null,string? amountOverrides=null,bool useMonthlyAmount=true)
        {
            var key=period.ToString("yyyy-MM");
            var overrides=rows.Where(o=>o.YearMonth==key).ToList();
            var total=useMonthlyAmount?MonthlyProjectionHelper.Amount(overrides,type,id,amount):amount;
            var dayAmounts=string.IsNullOrEmpty(amountOverrides)?new Dictionary<string,decimal>():System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,decimal>>(amountOverrides)??new();
            foreach(var part in DistributionHelper.Distribute(total,day,end,DistributionHelper.ParseExcludedDays(excluded),DateTime.DaysInMonth(period.Year,period.Month))) {
                var target=MonthlyProjectionHelper.Day(overrides,type,id,part.Key,period.Year,period.Month);
                var date=period.AddDays(target-1);
                if(date>=month || rows.Any(o=>o.YearMonth==key && (o.SourceType=="Omitido:"+type || o.SourceType=="Gestionado:"+type) && o.SourceID==id && o.OriginalDay==target))continue;
                var value=(dayAmounts.GetValueOrDefault(part.Key.ToString(),part.Value))*(currency=="USD"?mep:1);
                if(value<=0)continue;
                result.Add(new DailyBalanceItemDto {SourceType=type,SourceId=id,Day=today.Day,IsOverdue=true,
                    PendingOriginalDate=date.ToString("yyyy-MM-dd"),Description=$"{name} · pendiente desde {date:dd/MM/yyyy}",
                    Amount=value,AmountFmt=value.ToString("C",CultureInfo.GetCultureInfo("es-AR")),IsIncome=income,
                    FundingAccountId=account?.Type!=AccountType.TarjetaCredito?account?.ID:null,FundingAccountName=account?.DisplayName,
                    Loan=loan==null?null:LoanProjectionHelper.Summary(loan),LoanInstallmentNumber=ordinal});
            }
        }
        IEnumerable<DateTime> Months(DateTime? start,string? single)
        {
            if(single!=null) {
                if(DateTime.TryParseExact(single+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) && date<month)yield return date;
                yield break;
            }
            if(!start.HasValue)yield break; // No evidence of when older recurring obligations started.
            for(var date=new DateTime(start.Value.Year,start.Value.Month,1);date<month;date=date.AddMonths(1))yield return date;
        }
        foreach(var t in manual.Where(t=>t.Loan==null || (t.LoanInstallmentNumber>t.Loan.PaidInstallments && !t.Loan.SettledAt.HasValue)))
            Add("Planificado",t.ID,new(t.DateTransaction!.Value.Year,t.DateTransaction.Value.Month,1),t.DateTransaction.Value.Day,
                t.Amount,t.Category.Type=="Ingreso",t.Description,t.Account,t.Currency,t.DistributionEndDay,t.ExcludedDays,t.Loan,t.LoanInstallmentNumber,t.DayAmountOverrides);
        foreach(var f in expenses) {
            if(InterestExpenseHelper.IsSettledPeriod(f,settledInterestPeriods))continue;
            if(f.Account?.Type==AccountType.TarjetaCredito)continue; // Card liabilities belong to their statement, not another cash payment.
            foreach(var period in Months(f.Loan==null?f.StartDate:LoanProjectionHelper.FirstPendingDate(f),f.PaymentYearMonth)) {
                var key=period.ToString("yyyy-MM");
                if((f.PausedMonths??"").Split(',').Select(s=>s.Trim()).Contains(key))continue;
                var ordinal=f.Loan==null?null:LoanProjectionHelper.InstallmentForMonth(f,period.Year,period.Month);
                if(f.Loan!=null && !ordinal.HasValue)continue;
                if(f.Loan==null && (payments.Any(t=>t.FixedExpenseID==f.ID && PaidIn(t,"GastoFijo",f.ID,period))
                    || cardPayments.Any(t=>t.FixedExpenseID==f.ID && t.TransactionDate.Year==period.Year && t.TransactionDate.Month==period.Month)
                    || (f.LastGeneratedDate?.ToString("yyyy-MM")==key && !rows.Any(o=>o.SourceType=="Gestionado:GastoFijo" && o.SourceID==f.ID))))continue;
                Add("GastoFijo",f.ID,period,f.PaymentDay,f.Amount,false,f.Name,f.Account,f.Currency,f.DistributionEndDay,f.ExcludedDays,f.Loan,ordinal);
            }
        }
        foreach(var f in incomes)foreach(var period in Months(f.StartDate,f.CollectionYearMonth)) {
            var key=period.ToString("yyyy-MM");
            if((f.PausedMonths??"").Split(',').Select(s=>s.Trim()).Contains(key) || f.Person?.CollectedMonths?.Split(',').Select(s=>s.Trim()).Contains(key)==true)continue;
            var periodReceipts=payments.Where(t=>t.FixedIncomeID==f.ID && (f.CollectionYearMonth!=null || PaidIn(t,"IngresoFijo",f.ID,period))).ToList();
            // Older single receipts settled the occurrence at its historical amount. Today's editable amount cannot create a retroactive shortfall.
            if(!f.PersonID.HasValue && f.CollectionYearMonth==null && !f.DistributionEndDay.HasValue && f.ReceiptProgressYearMonth!=key
                && periodReceipts.Count>0)continue;
            var receipts=payments.Where(t=>t.FixedIncomeID==f.ID && (f.CollectionYearMonth!=null || PaidIn(t,"IngresoFijo",f.ID,period))).Sum(t=>t.Amount);
            if(f.LastGeneratedDate.HasValue && (f.CollectionYearMonth!=null || (f.LastGeneratedDate.Value.ToString("yyyy-MM")==key && !rows.Any(o=>o.SourceType=="Gestionado:IngresoFijo" && o.SourceID==f.ID))))continue;
            var progress=f.CollectionYearMonth!=null || f.ReceiptProgressYearMonth==key?f.ReceivedAmount:0;
            var baseAmount=MonthlyProjectionHelper.Amount(rows.Where(o=>o.YearMonth==key),"IngresoFijo",f.ID,f.Amount);
            var remaining=Math.Max(0,baseAmount-Math.Max(progress,receipts)/(f.Currency=="USD" && mep>0?mep:1));
            if(remaining<=0)continue;
            Add(f.PersonID.HasValue?"Personas":"IngresoFijo",f.PersonID??f.ID,period,f.ReceiptDay,remaining,true,f.Name,f.Account,f.Currency,f.DistributionEndDay,f.ExcludedDays,useMonthlyAmount:false);
        }
        return result;
    }
}
