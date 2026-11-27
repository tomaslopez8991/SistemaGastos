using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.CreditCardSimulation;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Wrappers;
using SistemaGastos.Domain.Enums;
namespace SistemaGastos.Controllers;

[Authorize]
[Route("CreditCardSimulation")]
public class CreditCardSimulationController(IApplicationDbContext context,ICurrentUserService currentUser,IDolarService dolar) : Controller
{
    private int UserID=>currentUser.UserId??0;
    [HttpGet("Accounts")]
    public async Task<IActionResult> Accounts(CancellationToken ct)=>Ok(Response<object>.Ok(await context.Account.AsNoTracking()
        .Where(a=>a.UserID==UserID && a.Type==AccountType.TarjetaCredito && a.Currency=="ARS")
        .Select(a=>new{a.ID,a.Name}).ToListAsync(ct)));
    private async Task<SistemaGastos.Domain.Models.Account> Card(int id,CancellationToken ct)=>await context.Account.AsNoTracking()
        .SingleOrDefaultAsync(a=>a.ID==id && a.UserID==UserID && a.Type==AccountType.TarjetaCredito && a.Currency=="ARS",ct)
        ??throw new ArgumentException("Elegí una tarjeta ARS propia para simular el grupo de monedas.");
    [HttpGet("Data")]
    public async Task<IActionResult> Data(int accountID,CancellationToken ct){
        try{
            var card=await Card(accountID,ct);var month=DateTime.Today.ToString("yyyy-MM");
            var cards=await context.Account.AsNoTracking().Where(a=>a.UserID==UserID && a.Type==AccountType.TarjetaCredito).ToListAsync(ct);
            var usd=cards.FirstOrDefault(a=>a.Currency=="USD" && CreditCardAccountGroupHelper.GetKey(a)==CreditCardAccountGroupHelper.GetKey(card));
            var ids=new[]{card.ID,usd?.ID??0};
            var bills=await context.FixedExpense.AsNoTracking().Where(f=>f.UserID==UserID && f.CreditCardAccountID.HasValue && ids.Contains(f.CreditCardAccountID.Value)
                && f.PaymentYearMonth!=null && string.Compare(f.PaymentYearMonth,month)<=0 && !f.RolledOverDate.HasValue)
                .OrderByDescending(f=>f.PaymentYearMonth).ThenByDescending(f=>f.ID).ToListAsync(ct);
            var arsBill=bills.FirstOrDefault(f=>f.CreditCardAccountID==card.ID);var usdBill=bills.FirstOrDefault(f=>f.CreditCardAccountID==usd?.ID);
            var due=arsBill?.StatementDueDate??new DateTime(DateTime.Today.Year,DateTime.Today.Month,Math.Clamp(card.DueDay??10,1,DateTime.DaysInMonth(DateTime.Today.Year,DateTime.Today.Month)));
            var rate=card.CreditCardConfiguration.EstimatedExchangeRate??await dolar.GetDolarBolsaAsync();
            var alreadyPaid=arsBill==null?0:await context.Transaction.Where(t=>t.FixedExpenseID==arsBill.ID).SumAsync(t=>t.Amount,ct);
            var input=new CreditCardSimulationInput{AccountID=card.ID,CurrentArs=arsBill?.Amount??Math.Abs(card.Balance),CurrentUsd=usdBill?.Amount??(usd==null?0:Math.Abs(usd.Balance)),
                ReportedMinimum=arsBill?.StatementMinimumPayment.HasValue==true?Math.Max(0,arsBill.StatementMinimumPayment.Value-alreadyPaid):card.EffectiveMinimumPayment,
                CurrentIncludedInterest=Math.Max(0,(arsBill?.FinancingInterest??0)-alreadyPaid),
                DueDate=due,NextDueDate=due.AddMonths(1),PaymentDate=DateTime.Today>due?DateTime.Today:due,ExchangeRate=rate};
            if(input.ReportedMinimum.HasValue)input.ReportedMinimum=Math.Clamp(input.ReportedMinimum.Value,0,input.CurrentArs+input.CurrentUsd*rate);
            input.CurrentIncludedInterest=Math.Min(input.CurrentArs,input.CurrentIncludedInterest);
            var schedule=await Schedule(card,input,ct);input.NextPurchasesArs=schedule[0].Ars;input.NextPurchasesUsd=schedule[0].Usd;
            return Ok(Response<object>.Ok(new{Input=input,Configuration=card.CreditCardConfiguration,AnnualRate=card.CreditCardFinancingAnnualRate,
                HasComponentRules=card.CreditCardConfiguration.UseComponentMinimum,HasSavedStatement=arsBill!=null}));
        }catch(ArgumentException e){return Ok(Response<object>.Fail(e.Message));}
    }
    private async Task<List<SimulationPurchase>> Schedule(SistemaGastos.Domain.Models.Account card,CreditCardSimulationInput input,CancellationToken ct){
        if(input.IgnoreLoadedPurchases)return Enumerable.Range(0,6).Select(_=>new SimulationPurchase(0,0,new(0,0,0,0))).ToList();
        var rows=await context.CreditCardTransaction.AsNoTracking().Include(t=>t.Account).Where(t=>t.Account!.UserID==UserID).ToListAsync(ct);
        rows=rows.Where(t=>t.Account!=null && CreditCardAccountGroupHelper.GetKey(t.Account)==CreditCardAccountGroupHelper.GetKey(card)).ToList();
        return Enumerable.Range(0,6).Select(i=>{
            var m=input.NextDueDate.AddMonths(i);var ars=rows.Where(t=>t.Account!.Currency=="ARS").ToList();var usd=rows.Where(t=>t.Account!.Currency=="USD");
            return new SimulationPurchase(ars.Sum(t=>CreditCardProjectionHelper.GetAmountDueArs(t,m,DateTime.Today,1)),
                usd.Sum(t=>CreditCardProjectionHelper.GetAmountDueArs(t,m,DateTime.Today,1)),CreditCardMinimumHelper.Classify(ars,m,DateTime.Today));
        }).ToList();
    }
    [HttpPost("Calculate"),ValidateAntiForgeryToken]
    public async Task<IActionResult> Calculate([FromBody]CreditCardSimulationInput input,CancellationToken ct){
        if(!ModelState.IsValid)return Ok(Response<object>.Fail("Revisá los datos de la simulación."));
        try{var card=await Card(input.AccountID,ct);var schedule=await Schedule(card,input,ct);
            return Ok(Response<CardSimulationResult>.Ok(CreditCardSimulationCalculator.Run(card,input,schedule)));
        }catch(ArgumentException e){return Ok(Response<object>.Fail(e.Message));}
    }
}
