using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Debts;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Wrappers;
using SistemaGastos.Domain.Enums;
namespace SistemaGastos.Controllers;

[Authorize]
[Route("Debt")]
public class DebtController(IApplicationDbContext context, IMediator mediator, ICurrentUserService currentUser) : Controller
{
    private int UserID => currentUser.UserId ?? 0;
    private PersonalDebtService Service => new(context,mediator);
    [HttpGet("GetList")]
    public async Task<IActionResult> GetList(CancellationToken ct) => Ok(Response<List<DebtView>>.Ok(await mediator.Send(new GetDebtsQuery(UserID),ct)));
    [HttpGet("Accounts")]
    public async Task<IActionResult> Accounts(CancellationToken ct) {
        var accounts=await context.Account.AsNoTracking().Where(a=>a.UserID==UserID && a.Currency=="ARS"
            && a.Type!=AccountType.TarjetaCredito && a.Type!=AccountType.Crypto).ToListAsync(ct);
        var overdrafts=await context.AccountInterestSetting.AsNoTracking().Where(s=>s.UserID==UserID && s.Enabled)
            .Select(s=>s.AccountID).ToListAsync(ct);
        return Ok(Response<object>.Ok(accounts.Select(a=>new {a.ID,a.Name,a.Balance,a.BalanceWarningThreshold,
            MinimumBalance=SistemaGastos.Application.Helpers.PersonalDebtLimits.MinimumBalance(a,overdrafts.Contains(a.ID))})));
    }
    [HttpGet("SearchOrigin")]
    public async Task<IActionResult> SearchOrigin(string? text,DateTime? from,DateTime? to,CancellationToken ct)
    {
        var query=context.Transaction.AsNoTracking().Where(t=>t.Account!.UserID==UserID && t.Account!.Currency=="ARS" && t.Category!.Type=="Ingreso");
        if(!string.IsNullOrWhiteSpace(text)){text=text.Trim();query=query.Where(t=>t.Description.Contains(text));}
        if(from.HasValue)query=query.Where(t=>t.Date>=from.Value.Date);
        if(to.HasValue){var end=to.Value.Date.AddDays(1);query=query.Where(t=>t.Date<end);}
        return Ok(Response<object>.Ok(await query.OrderByDescending(t=>t.Date).ThenByDescending(t=>t.ID).Take(50)
            .Select(t=>new{t.ID,t.Description,t.Amount,t.Date,t.AccountID,AccountName=t.Account!.Name}).ToListAsync(ct)));
    }
    private async Task<IActionResult> Write(Func<Task<object>> action)
    {
        if(!ModelState.IsValid)return Ok(Response<object>.Fail("Revisá los campos del formulario."));
        try { return Ok(Response<object>.Ok(await action())); }
        catch(ArgumentException e){return Ok(Response<object>.Fail(e.Message));}
        catch(DbUpdateConcurrencyException){return Ok(Response<object>.Fail("La deuda cambió en otra operación. Actualizá y volvé a intentarlo."));}
        catch(DbUpdateException){return Ok(Response<object>.Fail("El registro ya cambió o la operación ya fue registrada. Actualizá antes de reintentar."));}
    }
    [HttpPost("Save"),ValidateAntiForgeryToken]
    public Task<IActionResult> Save([FromBody] DebtInput input,CancellationToken ct) => Write(async()=>await Service.Save(UserID,input,ct));
    [HttpPost("Pay"),ValidateAntiForgeryToken]
    public Task<IActionResult> Pay([FromBody] DebtPaymentInput input,CancellationToken ct) => Write(async()=>{await Service.Pay(UserID,input,ct);return true;});
    [HttpPost("Plan"),ValidateAntiForgeryToken]
    public Task<IActionResult> Plan([FromBody] DebtPlanRequest input,CancellationToken ct)=>Write(async()=>{await Service.Plan(UserID,input.DebtID,input.PlanID,input.Date,input.Amount,input.AccountID,input.Remove,ct);return true;});
    [HttpPost("Recommend"),ValidateAntiForgeryToken]
    public Task<IActionResult> Recommend([FromBody] DebtRecommendationRequest input,CancellationToken ct)=>Write(async()=>await Service.Recommend(UserID,input.DebtID,input.AccountID,input.Buffer,input.Horizon,ct));
    [HttpPost("AcceptRecommendation"),ValidateAntiForgeryToken]
    public Task<IActionResult> Accept([FromBody] DebtRecommendationRequest input,CancellationToken ct)=>Write(async()=>{await Service.Accept(UserID,input.DebtID,input.AccountID,input.Buffer,input.Horizon,input.Token,ct);return true;});
}
public class DebtPlanRequest
{
    public int DebtID{get;set;}
    public int? PlanID{get;set;}
    public DateTime Date{get;set;}
    public decimal Amount{get;set;}
    public int AccountID{get;set;}
    public bool Remove{get;set;}
}
public class DebtRecommendationRequest
{
    public int DebtID{get;set;}
    public int AccountID{get;set;}
    public decimal Buffer{get;set;}
    public int Horizon{get;set;}=90;
    public string Token{get;set;}="";
}
