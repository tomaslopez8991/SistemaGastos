using SistemaGastos.Domain.Models;
using System.Text.Json;
namespace SistemaGastos.Application.Helpers;

public record CardPurchaseBuckets(decimal Short,decimal Medium,decimal Long,decimal Advances,bool Estimated=false,decimal StatementCharges=0)
{
    public decimal Total => Short+Medium+Long+Advances+StatementCharges;
}
public record CardMinimumLine(string Concept,decimal Basis,decimal Percentage,decimal Amount);
public record CardMinimumBreakdown(List<CardMinimumLine> Lines,decimal RegularMinimum,decimal FinancingExcess,
    decimal ExcessTopUp,decimal Minimum,bool EstimatedComposition,string Notice,CardPurchaseBuckets Purchases);
public static class CreditCardMinimumHelper
{
    public static decimal Gross(FixedExpense s,decimal paymentsNative) => s.StatementPurchases.HasValue
        ? Math.Max(0,s.StatementPurchases.Value+s.FinancedPrincipal+s.FinancingInterest+s.FinancingVat+s.FinancingStampTax+(s.StatementAdditionalCharges??0))
        : Math.Max(0,s.Amount+paymentsNative);
    public static CardPurchaseBuckets Classify(IEnumerable<CreditCardTransaction> transactions,DateTime month,DateTime current,bool currentCycle=false)
    {
        decimal low=0,mid=0,high=0,cash=0,charges=0;
        foreach(var tx in transactions){var amount=currentCycle?tx.Amount:CreditCardProjectionHelper.GetAmountDueArs(tx,month,current,1m);
            if(tx.IsStatementCharge)charges+=amount;else if(tx.IsCashAdvance)cash+=amount;else if((tx.Installments??1)<=3)low+=amount;else if(tx.Installments<=12)mid+=amount;else high+=amount;}
        return new(low,mid,high,cash,false,charges);
    }
    public static decimal EstimateUsdCharges(Account ars,IEnumerable<CreditCardTransaction> rows,DateTime month,DateTime current,decimal mep) {
        if(ars.Currency!="ARS" || ars.CreditCardConfiguration.UsdPerceptionRate<=0)return 0;
        var usd=rows.Where(t=>t.Account?.Currency=="USD" && CreditCardAccountGroupHelper.GetKey(t.Account)==CreditCardAccountGroupHelper.GetKey(ars))
            .Sum(t=>CreditCardProjectionHelper.GetAmountDueArs(t,month,current,1));
        return Math.Round(usd*mep*ars.CreditCardConfiguration.UsdPerceptionRate/100m,2);
    }
    public static CardMinimumBreakdown? Read(FixedExpense statement) {
        try{return statement.StatementMinimumDetails==null?null:JsonSerializer.Deserialize<CardMinimumBreakdown>(statement.StatementMinimumDetails);}
        catch(JsonException){return null;}
    }
    public static CardMinimumBreakdown Calculate(CreditCardConfiguration rules,FixedExpense statement,
        FixedExpense? previous,decimal priorPayments,CardPurchaseBuckets? purchases=null)
    {
        rules.Validate();var gross=Gross(statement,0);var current=Math.Max(0,statement.StatementPurchases??0);
        purchases??=Read(statement)?.Purchases??new(current,0,0,0,true);
        purchases=new(Math.Max(0,purchases.Short),Math.Max(0,purchases.Medium),Math.Max(0,purchases.Long),Math.Max(0,purchases.Advances),
            purchases.Estimated || purchases.Short<0 || purchases.Medium<0 || purchases.Long<0 || purchases.Advances<0 || purchases.StatementCharges<0,Math.Max(0,purchases.StatementCharges));
        if(purchases.Total!=current) {
            if(purchases.Total>current && purchases.Total>0){var factor=current/purchases.Total;purchases=new(purchases.Short*factor,purchases.Medium*factor,purchases.Long*factor,purchases.Advances*factor,true,purchases.StatementCharges*factor);}
            else purchases=purchases with{Short=purchases.Short+current-purchases.Total,Estimated=true};
        }
        var lines=new List<CardMinimumLine>();
        void Add(string name,decimal basis,decimal pct){basis=Math.Max(0,basis);lines.Add(new(name,Math.Round(basis,2),pct,Math.Round(basis*pct/100m,2)));}
        var charges=purchases.StatementCharges+statement.FinancingInterest+statement.FinancingVat+statement.FinancingStampTax+(statement.StatementAdditionalCharges??0);
        var carriedBase=Math.Max(0,statement.FinancedPrincipal+Math.Min(0,statement.StatementPurchases??0));
        var missed=previous==null?0:Math.Min(carriedBase,Math.Max(0,(previous.StatementMinimumPayment??0)-priorPayments));
        Add("Intereses, cargos, comisiones e impuestos",charges,rules.ChargesPercentage);
        Add("Mínimo anterior pendiente (parte del saldo anterior)",missed,rules.UnpaidMinimumPercentage);
        Add("Saldo anterior restante, sin repetir mínimo impago",Math.Max(0,carriedBase-missed),rules.PreviousBalancePercentage);
        Add("Compras de 1 a 3 cuotas",purchases.Short,rules.ShortPurchasesPercentage);
        Add("Compras de 4 a 12 cuotas",purchases.Medium,rules.MediumPurchasesPercentage);
        Add("Compras de 13 o más cuotas",purchases.Long,rules.LongPurchasesPercentage);
        Add("Adelantos de efectivo",purchases.Advances,rules.CashAdvancePercentage);
        var regular=Math.Min(gross,lines.Sum(l=>l.Amount));
        var excess=rules.FinancingLimit.HasValue?Math.Max(0,gross-rules.FinancingLimit.Value):0;
        // Excess is a floor. Add only the part not already covered by the base minimum.
        var requiredExcess=Math.Round(excess*rules.ExcessPercentage/100m,2);
        var topup=Math.Max(0,requiredExcess-regular);
        var minimum=Math.Round(Math.Min(gross,regular+topup),2);
        return new(lines,regular,Math.Round(excess,2),Math.Round(topup,2),minimum,purchases.Estimated,
            "Estimación por componentes. El excedente eleva el mínimo sin sumarse dos veces a importes ya cubiertos. La imputación exacta del excedente, redondeos y conceptos internos depende del banco; prevalece el mínimo informado.",purchases);
    }
    public static bool Estimate(Account card,FixedExpense statement,FixedExpense? previous,decimal previousPaymentsNative,
        CardPurchaseBuckets? purchases=null)
    {
        if(card.CreditCardConfiguration.UseComponentMinimum && card.Currency=="ARS") {
            var details=Calculate(card.CreditCardConfiguration,statement,previous,previousPaymentsNative,purchases);
            if(statement.StatementMinimumPayment.HasValue && !statement.StatementMinimumEstimatedPercentage.HasValue) {
                statement.StatementMinimumDetails??=JsonSerializer.Serialize(details);return false;
            }
            statement.StatementMinimumPayment=details.Minimum;statement.StatementMinimumEstimatedPercentage=0;
            statement.StatementMinimumDetails=JsonSerializer.Serialize(details);return true;
        }
        if(statement.StatementMinimumPayment.HasValue)return false;
        var gross=Gross(statement,0);if(gross<=0)return false;
        decimal? percentage=card.MinimumPaymentPercentage;
        if(!percentage.HasValue && previous!=null){percentage=previous.StatementMinimumEstimatedPercentage;
            if(!percentage.HasValue){var oldGross=Gross(previous,previousPaymentsNative);var min=previous.StatementMinimumPayment??card.MinimumPaymentManualOverride;
                if(min.HasValue && oldGross>0)percentage=Math.Round(Math.Clamp(min.Value/oldGross*100m,0,100),10);}}
        if(percentage.HasValue){statement.StatementMinimumEstimatedPercentage=Math.Clamp(percentage.Value,0,100);statement.StatementMinimumPayment=Math.Round(gross*statement.StatementMinimumEstimatedPercentage.Value/100m,2);return true;}
        if(previous==null && card.MinimumPaymentManualOverride.HasValue){statement.StatementMinimumPayment=Math.Clamp(card.MinimumPaymentManualOverride.Value,0,gross);return true;}
        return false;
    }
}
