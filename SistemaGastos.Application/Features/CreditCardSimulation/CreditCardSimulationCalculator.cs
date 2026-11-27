using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Application.Helpers;
namespace SistemaGastos.Application.Features.CreditCardSimulation;

public class CreditCardSimulationInput
{
    public bool IgnoreLoadedPurchases {get;set;}
    public int AccountID {get;set;}
    public decimal CurrentArs {get;set;}
    public decimal CurrentUsd {get;set;}
    public decimal? ReportedMinimum {get;set;}
    public decimal CurrentIncludedInterest {get;set;}
    public DateTime DueDate {get;set;}
    public DateTime PaymentDate {get;set;}
    public DateTime NextDueDate {get;set;}
    public decimal Payment {get;set;}
    public decimal ExchangeRate {get;set;}
    public decimal? NextPurchasesArs {get;set;}
    public decimal? NextPurchasesUsd {get;set;}
    public decimal NewInstallment {get;set;}
    public int NewInstallments {get;set;}
    public bool NextAlreadyIncludesInstallment {get;set;}=true;
    public decimal? MonthlyCustomPayment {get;set;}
}
public record SimulationPurchase(decimal Ars,decimal Usd,CardPurchaseBuckets Buckets);
public record CardSimulationRow(string Month,string DueDate,decimal OpeningUnpaidArs,decimal ConvertedUsd,
    decimal PurchasesArs,decimal PurchasesUsd,decimal HypotheticalInstallment,decimal Interest,decimal Penalty,
    decimal Vat,decimal Stamp,decimal Perceptions,decimal TotalArsEquivalent,decimal Minimum,decimal Paid,
    decimal RemainingArs,decimal RemainingUsd,decimal Excess,CardMinimumBreakdown? MinimumDetails);
public record CardSimulationScenario(string Name,decimal InitialPayment,decimal InitialRemainingArs,decimal InitialRemainingUsd,List<CardSimulationRow> Months);
public record CardSimulationResult(decimal InitialRemainingArs,decimal InitialRemainingUsd,decimal ExchangeRate,
    List<CardSimulationScenario> Scenarios,string Notice,decimal? CurrentMinimum);
public static class CreditCardSimulationCalculator
{
    private static (decimal Ars,decimal Usd,decimal ArsPaid,decimal TotalPaid) Allocate(decimal ars,decimal usd,decimal target,decimal rate) {
        var gross=Math.Round(ars+usd*rate,2);
        target=Math.Clamp(Math.Round(target,2),0,gross);
        var arsPaid=Math.Min(ars,target);
        var usdPaid=target>=gross?usd:Math.Min(usd,Math.Floor(Math.Max(0,target-arsPaid)/rate*100m)/100m);
        return (Math.Max(0,ars-arsPaid),Math.Max(0,usd-usdPaid),arsPaid,Math.Round(arsPaid+usdPaid*rate,2));
    }
    public static CardSimulationResult Run(Account card,CreditCardSimulationInput input,IReadOnlyList<SimulationPurchase> schedule)
    {
        card.CreditCardConfiguration.Validate();
        if(input.CurrentArs<0 || input.CurrentUsd<0 || input.Payment<0 || input.ReportedMinimum<0 || input.CurrentIncludedInterest<0
            || input.CurrentIncludedInterest>input.CurrentArs || input.ExchangeRate<=0 || input.ExchangeRate>1000000
            || input.NextPurchasesArs<0 || input.NextPurchasesUsd<0 || input.NewInstallment<0 || input.NewInstallments is <0 or >120
            || (input.NewInstallment>0 && input.NewInstallments==0) || input.MonthlyCustomPayment<0 || schedule.Count!=6
            || input.DueDate.Year<2000 || input.NextDueDate.Date<=input.DueDate.Date || input.NextDueDate>input.DueDate.AddMonths(2)
            || input.PaymentDate.Date>input.NextDueDate.Date || input.PaymentDate.Date<input.DueDate.AddMonths(-2).Date
            || input.Payment>input.CurrentArs+input.CurrentUsd*input.ExchangeRate || input.ReportedMinimum>input.CurrentArs+input.CurrentUsd*input.ExchangeRate
            || new[]{input.CurrentArs,input.Payment,input.NewInstallment,input.NextPurchasesArs??0,input.MonthlyCustomPayment??0}.Any(x=>x>1000000000000m))
            throw new ArgumentException("Revisá saldos, pago, fechas, cotización y cuotas de la simulación.");
        var initial=Allocate(input.CurrentArs,input.CurrentUsd,input.Payment,input.ExchangeRate);
        var initialArs=initial.Ars;var initialUsd=initial.Usd;
        var results=new List<CardSimulationScenario>();
        foreach(var mode in new[]{TcProjectionMode.Minimo,TcProjectionMode.Personalizado,TcProjectionMode.Total}){
            var currentTotal=Math.Round(input.CurrentArs+input.CurrentUsd*input.ExchangeRate,2);
            var fallbackCurrentMinimum=card.MinimumPaymentPercentage.HasValue?currentTotal*card.MinimumPaymentPercentage.Value/100m:currentTotal;
            if(card.CreditCardConfiguration.UseComponentMinimum)fallbackCurrentMinimum=CreditCardMinimumHelper.Calculate(card.CreditCardConfiguration,
                new SistemaGastos.Domain.Models.FixedExpense{Amount=currentTotal,StatementPurchases=Math.Max(0,currentTotal-input.CurrentIncludedInterest),FinancingInterest=input.CurrentIncludedInterest},null,0).Minimum;
            var initialPayment=Math.Min(currentTotal,mode==TcProjectionMode.Total?currentTotal:mode==TcProjectionMode.Minimo?input.ReportedMinimum??fallbackCurrentMinimum:input.Payment);
            var allocation=Allocate(input.CurrentArs,input.CurrentUsd,initialPayment,input.ExchangeRate);
            var scenarioArs=allocation.Ars;var scenarioUsd=allocation.Usd;initialPayment=allocation.TotalPaid;
            var previous=new SistemaGastos.Domain.Models.FixedExpense{Currency="ARS",Amount=scenarioArs,PaymentYearMonth=input.DueDate.ToString("yyyy-MM"),
                PaymentDay=input.DueDate.Day,StatementDueDate=input.DueDate.Date,FinancingInterest=input.CurrentIncludedInterest,
                StatementMinimumPayment=input.ReportedMinimum};
            var previousPayments=new List<(DateTime Date,decimal Amount)>{(input.PaymentDate.Date,allocation.ArsPaid)};
            var usdRemaining=scenarioUsd;decimal credit=0;var rows=new List<CardSimulationRow>();
            for(var i=0;i<6;i++){
                var date=input.NextDueDate.AddMonths(i);var basis=schedule[i];
                var quota=i<input.NewInstallments?input.NewInstallment:0;
                var purchases=basis.Ars;var dollars=basis.Usd;var buckets=basis.Buckets;
                if(i==0 && input.NextPurchasesArs.HasValue){purchases=input.NextPurchasesArs.Value;if(purchases!=basis.Ars)buckets=new(purchases,0,0,0,true);}
                if(i==0 && input.NextPurchasesUsd.HasValue)dollars=input.NextPurchasesUsd.Value;
                if(quota>0){
                    if(i==0 && input.NextAlreadyIncludesInstallment){
                        if(quota>purchases)throw new ArgumentException("La cuota incluida supera los consumos del próximo resumen.");
                        // First-period total already contains the all-in quota. Classify it; do not add it again.
                        buckets=new(Math.Max(0,purchases-quota),input.NewInstallments<=3?0:input.NewInstallments<=12?quota:0,
                            input.NewInstallments>=13?quota:0,0,true);
                        if(input.NewInstallments<=3)buckets=buckets with{Short=purchases};
                    } else {
                        purchases+=quota;
                        buckets=input.NewInstallments<=3?buckets with{Short=buckets.Short+quota}:input.NewInstallments<=12
                            ?buckets with{Medium=buckets.Medium+quota}:buckets with{Long=buckets.Long+quota};
                    }
                }
                purchases-=credit;credit=0;
                var converted=Math.Round(usdRemaining*input.ExchangeRate,2);
                var priorArs=previous.Amount;
                previous.Amount+=converted; // USD left unpaid becomes ARS once, at the estimated maturity quote.
                var perception=Math.Round((dollars*input.ExchangeRate)*card.CreditCardConfiguration.UsdPerceptionRate/100m,2);
                var state=new CreditCardProjectionHelper.StatementState(previous,previousPayments);
                var statement=CreditCardProjectionHelper.ProjectNextStatement(card,new(date.Year,date.Month,1),purchases,state,date,
                    purchaseBuckets:buckets,additionalCharges:perception);
                if(statement.Amount<0){credit=-statement.Amount;statement.Amount=0;}
                // Group minimum in ARS includes current USD equivalent; native USD remains separately visible.
                var dollarEquivalent=Math.Round(dollars*input.ExchangeRate,2);
                var combined=new SistemaGastos.Domain.Models.FixedExpense{Amount=statement.Amount+dollarEquivalent,StatementPurchases=purchases+dollarEquivalent,
                    FinancedPrincipal=statement.FinancedPrincipal,FinancingInterest=statement.FinancingInterest,FinancingVat=statement.FinancingVat,
                    FinancingStampTax=statement.FinancingStampTax,StatementAdditionalCharges=statement.StatementAdditionalCharges};
                CardMinimumBreakdown? detail=null;
                decimal minimum;
                if(card.CreditCardConfiguration.UseComponentMinimum){
                    detail=CreditCardMinimumHelper.Calculate(card.CreditCardConfiguration,combined,previous,previousPayments.Sum(p=>p.Amount),buckets with{Short=buckets.Short+dollarEquivalent});minimum=detail.Minimum;
                }else{
                    CreditCardMinimumHelper.Estimate(card,combined,previous,previousPayments.Sum(p=>p.Amount));minimum=combined.StatementMinimumPayment??combined.Amount;
                }
                statement.StatementMinimumPayment=minimum;
                var total=combined.Amount;
                var pay=Math.Min(total,mode==TcProjectionMode.Total?total:mode==TcProjectionMode.Minimo?minimum:input.MonthlyCustomPayment??input.Payment);
                var allocated=Allocate(statement.Amount,dollars,pay,input.ExchangeRate);
                var arsPaid=allocated.ArsPaid;pay=allocated.TotalPaid;
                statement.Amount=allocated.Ars;usdRemaining=allocated.Usd;
                var excess=card.CreditCardConfiguration.FinancingLimit.HasValue?Math.Max(0,total-card.CreditCardConfiguration.FinancingLimit.Value):0;
                rows.Add(new(date.ToString("yyyy-MM"),date.ToString("yyyy-MM-dd"),priorArs,converted,purchases,dollars,quota,
                    statement.FinancingInterest-(statement.StatementPenaltyInterest??0),statement.StatementPenaltyInterest??0,
                    statement.FinancingVat,statement.FinancingStampTax,perception,total,minimum,pay,statement.Amount,
                    usdRemaining,excess,detail));
                previous=statement;previousPayments=new(){(date.Date,arsPaid)};
            }
            results.Add(new(mode==TcProjectionMode.Minimo?"Mínimo":mode==TcProjectionMode.Total?"Total":"Personalizado",initialPayment,scenarioArs,scenarioUsd,rows));
        }
        return new(initialArs,initialUsd,input.ExchangeRate,results,
            "Simulación: no registra pagos ni consumos. USD impago se pesifica una sola vez al MEP estimado indicado; no reemplaza la cotización real del vencimiento. Las percepciones configuradas se agregan una vez sobre los nuevos consumos USD, no nuevamente al trasladar deuda anterior. Las cuotas ya incluyen sus costos. El mínimo informado prevalece; los siguientes son estimados por las reglas configuradas.",input.ReportedMinimum);
    }
}
