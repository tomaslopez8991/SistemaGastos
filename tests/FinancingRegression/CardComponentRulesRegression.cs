using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Features.CreditCardSimulation;
internal static class CardComponentRulesRegression
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS "+message);}
    public static void Run(){
        var terms=new CreditCardConfiguration{UseComponentMinimum=true};
        var statement=new FixedExpense{Amount=1419,StatementPurchases=400,FinancedPrincipal=1000,FinancingInterest=10,FinancingVat=2,FinancingStampTax=3,StatementAdditionalCharges=4};
        var prior=new FixedExpense{StatementMinimumPayment=200};
        var buckets=new CardPurchaseBuckets(100,100,50,100,false,50);
        var minimum=CreditCardMinimumHelper.Calculate(terms,statement,prior,50,buckets);
        Check(minimum.Minimum==392 && minimum.Lines.Single(l=>l.Concept.StartsWith("Intereses")).Amount==69,
            "Minimum includes charges and embedded standalone fees once plus each installment bucket at its configured rate");
        Check(minimum.Lines.Single(l=>l.Concept.StartsWith("Mínimo anterior")).Amount==150
            && minimum.Lines.Single(l=>l.Concept.StartsWith("Saldo anterior restante")).Amount==34,
            "Unpaid prior minimum is removed from the regular carried-principal pool to avoid counting it twice");
        terms.FinancingLimit=1000;terms.PurchaseLimit=10000;
        var withExcess=CreditCardMinimumHelper.Calculate(terms,statement,prior,50,buckets);
        Check(withExcess.FinancingExcess==419 && withExcess.ExcessTopUp==27 && withExcess.Minimum==419,
            "Financing excess tops up only the portion not already covered by the base minimum");
        terms.PurchaseLimit=500;
        Check(CreditCardMinimumHelper.Calculate(terms,statement,prior,50,buckets).Minimum==419,
            "Purchase limit never replaces the independent financing limit in minimum calculation");
        var card=new Account{ID=1,Name="Visa",Currency="ARS",Type=AccountType.TarjetaCredito,DueDay=11,ClosingDay=29,
            CreditCardFinancingAnnualRate=76.75m,CreditCardFinancingVatRate=21,CreditCardStampTaxRate=1.2m,
            CreditCardConfiguration=new(){UseComponentMinimum=true,FinancingLimit=5940000,PurchaseLimit=6600000,FinancingMonthlyRate=6.308m,UseMonthlyRate=true}};
        var official=new FixedExpense{Amount=9223439.07m,StatementPurchases=2704209.81m,FinancedPrincipal=5939677.28m,
            FinancingInterest=412156.65m,FinancingVat=86552.90m,FinancingStampTax=38925.64m,StatementAdditionalCharges=41916.79m,
            StatementMinimumPayment=3370500};
        CreditCardMinimumHelper.Estimate(card,official,null,0);
        Check(official.StatementMinimumPayment==3370500 && CreditCardMinimumHelper.Read(official)!=null
            && CreditCardMinimumHelper.Read(official).Minimum!=3370500,
            "Official Santander minimum remains authoritative while estimated component differences remain visible");
        var input=new CreditCardSimulationInput{AccountID=1,CurrentArs=9223439.07m,CurrentUsd=55.81m,ReportedMinimum=3370500,
            CurrentIncludedInterest=412156.65m,DueDate=new(2026,11,11),PaymentDate=new(2026,11,11),NextDueDate=new(2026,12,11),
            Payment=4200000,ExchangeRate=1500,NextPurchasesArs=1363230.16m,NextPurchasesUsd=49.85m,NewInstallment=703843.71m,
            NewInstallments=6,NextAlreadyIncludesInstallment=true,MonthlyCustomPayment=4200000};
        var schedule=Enumerable.Range(0,6).Select(_=>new SimulationPurchase(0,0,new(0,0,0,0))).ToList();
        var simulation=CreditCardSimulationCalculator.Run(card,input,schedule);
        var custom=simulation.Scenarios.Single(s=>s.Name=="Personalizado");
        Check(simulation.InitialRemainingArs==5023439.07m && simulation.InitialRemainingUsd==55.81m,
            "Real case 9,223,439.07 minus hypothetical payment 4,200,000 leaves exactly 5,023,439.07 ARS plus untouched native USD");
        Check(custom.Months.Count==6 && custom.Months[0].PurchasesArs==1363230.16m
            && custom.Months.Skip(1).All(r=>r.PurchasesArs==703843.71m)
            && custom.Months.Sum(r=>r.HypotheticalInstallment)==703843.71m*6,
            "Six-period case includes the first all-in quota already inside 1,363,230.16 and adds only one quota in each subsequent period");
        var expected=Math.Round((5023439.07m+55.81m*1500m)*.06308m,2);
        Check(custom.Months[0].Interest==expected && custom.Months[0].ConvertedUsd==83715 && custom.Months[0].PurchasesUsd==49.85m,
            "Monthly 6.308 percent finances only unpaid prior debt including once-pesified old USD, not the new all-in purchases");
        Check(simulation.Scenarios.Single(s=>s.Name=="Total").Months.All(r=>r.Interest==0 && r.RemainingArs==0 && r.RemainingUsd==0),
            "Paying total produces no revolving interest or commission duplicated onto the installment price");
        Check(simulation.Scenarios.Single(s=>s.Name=="Mínimo").InitialPayment==3370500 && custom.InitialPayment==4200000
            && simulation.Scenarios.Single(s=>s.Name=="Total").InitialPayment==9223439.07m+55.81m*1500,
            "Minimum, custom and total scenarios compare different actual-period hypothetical payments before their six future summaries");
        var taxTerms=card.CreditCardConfiguration;taxTerms.UsdPerceptionRate=30;card.CreditCardConfiguration=taxTerms;
        var taxed=CreditCardSimulationCalculator.Run(card,input,schedule).Scenarios.Single(s=>s.Name=="Personalizado");
        Check(taxed.Months[0].Perceptions==22432.50m && taxed.Months.Skip(1).All(r=>r.Perceptions==0),
            "USD perceptions are applied once to new dollar purchases and not again when old USD is carried into ARS");
        Check(taxed.Months.All(r=>r.Minimum>=0 && r.Minimum<=r.TotalArsEquivalent && r.Paid>=0),
            "All projected minimums and payments remain bounded by the statement debt");
        var today=new DateTime(2026,11,8);card.TcProjectionMode=TcProjectionMode.Total;card.TcDistributionStrategy=TcDistributionStrategy.Daily;
        var first=CreditCardProjectionHelper.CalendarPolicy(card,today,today,null);
        var second=CreditCardProjectionHelper.CalendarPolicy(card,today.AddMonths(1),today,null);
        var third=CreditCardProjectionHelper.CalendarPolicy(card,today.AddMonths(2),today,new(){Mode=TcProjectionMode.Total,DistributionStrategy=TcDistributionStrategy.Daily});
        Check(first.Mode==TcProjectionMode.Total && second.Mode==TcProjectionMode.Total && third.Mode==TcProjectionMode.Minimo
            && third.Strategy==TcDistributionStrategy.LumpSumBeforeDueDate,
            "Calendar retains current and next month settings and forces one minimum payment from the third month even with older total/distribution scenarios");
        var interestStatement=new FixedExpense{Amount=900,FinancingInterest=100,PaymentYearMonth="2026-11",StatementDueDate=new(2026,11,1),StatementMinimumPayment=100};
        var financed=CreditCardFinancingCalculator.Calculate(interestStatement,new(2026,11,11),36.5m,new[]{(new DateTime(2026,11,1),200m)},true);
        Check(financed.Interest==9 && financed.CarriedPrincipal==900,
            "Payments covering billed interest remove that paid interest from the exclusion before daily financing is calculated");
        var penalty=CreditCardFinancingCalculator.Penalty(interestStatement,new(2026,11,11),36.5m,new[]{(new DateTime(2026,11,6),50m)});
        Check(penalty==.65m,"Penalty accrues only on missing minimum after maturity and decreases on the actual partial-payment date");
        var early=CreditCardFinancingCalculator.Calculate(interestStatement,new(2026,11,11),36.5m,new[]{(new DateTime(2026,11,1),200m)},true);
        var late=CreditCardFinancingCalculator.Calculate(interestStatement,new(2026,11,11),36.5m,new[]{(new DateTime(2026,11,6),200m)},true);
        Check(late.Interest>early.Interest,"A delayed partial payment costs more than the same amount paid at maturity");
    }
}
