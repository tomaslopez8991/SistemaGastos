using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Domain.Enums;
using SistemaGastos.Domain.Models;
using SistemaGastos.Application.Features.TmpTransactions.Queries;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SistemaGastos.Application.Features.Debts;

public class DebtInput
{
    public int ID { get; set; }
    public string Creditor { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Principal { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? DueDate { get; set; }
    public int? OriginTransactionID { get; set; }
    public int AccountID { get; set; }
    public decimal SafetyBuffer { get; set; }
    public int InterestMode { get; set; }
    public decimal FixedInterest { get; set; }
    public decimal? AnnualRate { get; set; }
    public DateTime? RateEffectiveFrom { get; set; }
    public bool Archived { get; set; }
}
public class DebtPaymentInput
{
    public int DebtID { get; set; }
    public int AccountID { get; set; }
    public DateTime Date { get; set; }
    public decimal Amount { get; set; }
    public int? PlanID { get; set; }
    public Guid RequestKey { get; set; }
}
public record DebtSuggestion(List<DebtSuggestedPayment> Payments, decimal RemainingAtEnd, string Token, string Notice);
public record GetDebtsQuery(int UserID) : IRequest<List<DebtView>>;
public record DebtView(PersonalDebt Debt, PersonalDebtBalance Balance);
public class GetDebtsHandler(IApplicationDbContext context) : IRequestHandler<GetDebtsQuery,List<DebtView>>
{
    public async Task<List<DebtView>> Handle(GetDebtsQuery request,CancellationToken ct)
    {
        var debts=await context.PersonalDebt.AsNoTracking().Include(d=>d.Rates).Include(d=>d.Payments).Include(d=>d.Plans)
            .Where(d=>d.UserID==request.UserID).OrderBy(d=>d.Archived).ThenBy(d=>d.DueDate).ToListAsync(ct);
        return debts.Select(d=>new DebtView(d,PersonalDebtCalculator.Balance(d,DateTime.Today))).ToList();
    }
}

// All debt writes are separate from the original receipt; only actual new repayments create cash movements.
public class PersonalDebtService(IApplicationDbContext context, IMediator mediator)
{
    public async Task<PersonalDebt> Load(int user,int id,CancellationToken ct) =>
        await context.PersonalDebt.Include(d=>d.Rates).Include(d=>d.Payments).Include(d=>d.Plans)
            .SingleOrDefaultAsync(d=>d.UserID==user && d.ID==id,ct)
            ?? throw new ArgumentException("No se encontró la deuda.");
    private async Task<Account> Account(int user,int id,CancellationToken ct) =>
        await context.Account.SingleOrDefaultAsync(a=>a.UserID==user && a.ID==id && a.Currency=="ARS" && a.Type!=AccountType.TarjetaCredito && a.Type!=AccountType.Crypto,ct)
            ?? throw new ArgumentException("Elegí una cuenta de dinero disponible en ARS.");
    public async Task<int> Save(int user,DebtInput input,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(input.Creditor) || input.Creditor.Length>120 || input.Description.Length>500
            || input.Principal<=0 || input.Principal>1000000000m || input.Principal!=Math.Round(input.Principal,2) || input.FixedInterest!=Math.Round(input.FixedInterest,2) || input.StartDate.Date>DateTime.Today
            || input.StartDate.Year<2000 || input.DueDate?.Date<input.StartDate.Date
            || input.InterestMode is <0 or >3 || input.FixedInterest<0 || input.FixedInterest>1000000000m
            || input.SafetyBuffer>1000000000m || input.SafetyBuffer!=Math.Round(input.SafetyBuffer,2)
            || input.AnnualRate is <0 or >1000 || (input.AnnualRate.HasValue && input.AnnualRate!=Math.Round(input.AnnualRate.Value,4)))
            throw new ArgumentException("Revisá acreedor, capital, fechas e intereses.");
        var funding=await Account(user,input.AccountID,ct);
        var minimum=await PersonalDebtLimits.MinimumBalanceAsync(context,funding,ct);
        if(input.SafetyBuffer<minimum)throw new ArgumentException($"El saldo mínimo no puede ser inferior al límite de la cuenta ({minimum:N2} ARS).");
        var debt=input.ID==0?new PersonalDebt{UserID=user}:await Load(user,input.ID,ct);
        if(debt.Payments.Any() && (debt.Principal!=input.Principal || debt.StartDate.Date!=input.StartDate.Date
            || debt.InterestMode!=input.InterestMode || debt.FixedInterest!=input.FixedInterest || debt.OriginTransactionID!=input.OriginTransactionID))
            throw new ArgumentException("Con devoluciones registradas, conservá el capital, origen, fecha inicial y modalidad de interés.");
        if(input.OriginTransactionID.HasValue && (input.ID==0 || input.OriginTransactionID!=debt.OriginTransactionID
            || input.Principal!=debt.Principal || input.StartDate.Date!=debt.StartDate.Date))
        {
            var source=await context.Transaction.AsNoTracking().Include(t=>t.Account).Include(t=>t.Category)
                .SingleOrDefaultAsync(t=>t.ID==input.OriginTransactionID && t.Account!.UserID==user && t.Category!.Type=="Ingreso" && t.Account!.Currency=="ARS",ct)
                ?? throw new ArgumentException("El origen debe ser un ingreso propio en ARS.");
            if(source.Amount!=input.Principal || source.Date.Date!=input.StartDate.Date)
                throw new ArgumentException("El capital y la fecha deben coincidir con el movimiento de origen.");
            if(await context.PersonalDebt.AnyAsync(d=>d.UserID==user && d.OriginTransactionID==source.ID && d.ID!=debt.ID,ct))
                throw new ArgumentException("Ese ingreso ya está vinculado a otra deuda.");
            debt.OriginDescription=source.Description;
        }
        else if(!input.OriginTransactionID.HasValue) debt.OriginDescription=null;
        if(input.InterestMode is 1 or 2 && !input.AnnualRate.HasValue && debt.Rates.Count==0)
            throw new ArgumentException("Ingresá una TNA y su fecha de vigencia.");
        if(input.AnnualRate.HasValue && input.InterestMode is 1 or 2)
        {
            var effective=(input.RateEffectiveFrom??input.StartDate).Date;
            if(effective<input.StartDate.Date || effective>DateTime.Today) throw new ArgumentException("La vigencia debe estar entre el inicio y hoy.");
            var old=debt.Rates.FirstOrDefault(r=>r.EffectiveFrom.Date==effective);
            if(old?.AnnualRate!=input.AnnualRate && debt.Payments.Any(p=>p.Date.Date>=effective))
                throw new ArgumentException("La nueva tasa debe comenzar después de la última devolución; se conserva el historial.");
            if(old==null) debt.Rates.Add(new(){EffectiveFrom=effective,AnnualRate=input.AnnualRate.Value});
            else old.AnnualRate=input.AnnualRate.Value;
        }
        debt.Creditor=input.Creditor.Trim();debt.Description=input.Description.Trim();debt.Principal=Math.Round(input.Principal,2);
        debt.StartDate=input.StartDate.Date;debt.DueDate=input.DueDate?.Date;debt.OriginTransactionID=input.OriginTransactionID;
        debt.AccountID=input.AccountID;debt.SafetyBuffer=input.SafetyBuffer;debt.InterestMode=input.InterestMode;
        debt.FixedInterest=Math.Round(input.FixedInterest,2);debt.Archived=input.Archived;debt.UpdatedAt=DateTime.UtcNow;
        if(debt.Archived) context.PersonalDebtPlan.RemoveRange(debt.Plans.Where(p=>!p.Completed));
        if(!debt.Archived) {
            var simulated=debt.Payments.ToList();
            foreach(var plan in debt.Plans.Where(p=>!p.Completed).OrderBy(p=>p.Date)){
                if(plan.Date.Date<debt.StartDate || plan.Amount>PersonalDebtCalculator.Balance(debt,plan.Date,simulated).Total)
                    throw new ArgumentException("La configuración deja pagos previstos fuera del saldo o la fecha de inicio. Ajustá los pagos antes de guardar.");
                simulated.Add(new(){Date=plan.Date,Amount=plan.Amount});
            }
        }
        _ = PersonalDebtCalculator.Balance(debt,DateTime.Today);
        if(input.ID==0)context.PersonalDebt.Add(debt);
        await context.SaveChangesAsync(ct);return debt.ID;
    }
    public async Task Pay(int user,DebtPaymentInput input,CancellationToken ct)
    {
        await using var transactionScope = await context.BeginSerializableTransactionAsync(ct);
        if(input.RequestKey==Guid.Empty || input.Amount<=0 || input.Amount!=Math.Round(input.Amount,2)) throw new ArgumentException("Importe o identificador de pago inválido.");
        var debt=await Load(user,input.DebtID,ct);
        var duplicate=await context.PersonalDebtPayment.SingleOrDefaultAsync(p=>p.RequestKey==input.RequestKey,ct);
        if(duplicate!=null) {
            if(duplicate.PersonalDebtID!=debt.ID || duplicate.Amount!=input.Amount || duplicate.AccountID!=input.AccountID || duplicate.Date.Date!=input.Date.Date)
                throw new ArgumentException("El pago ya fue procesado con otros datos.");
            return;
        }
        if(debt.Archived || input.Date.Date<debt.StartDate || input.Date.Date>DateTime.Today || debt.Payments.Any(p=>p.Date.Date>input.Date.Date))
            throw new ArgumentException("La fecha debe estar entre la última devolución y hoy.");
        var account=await Account(user,input.AccountID,ct);
        var balance=PersonalDebtCalculator.Balance(debt,input.Date);
        if(input.Amount>balance.Total) throw new ArgumentException("El pago supera el saldo pendiente a esa fecha.");
        var plan=input.PlanID.HasValue?debt.Plans.SingleOrDefault(p=>p.ID==input.PlanID):null;
        if(input.PlanID.HasValue && (plan==null || plan.Completed)) throw new ArgumentException("La devolución planificada ya no está pendiente.");
        var interestPaid=Math.Min(balance.Interest,input.Amount);
        var category=await context.Category.FirstOrDefaultAsync(c=>c.Type=="Gasto" && c.Name=="Devolución de deudas",ct);
        if(category==null){category=new Category{Name="Devolución de deudas",Type="Gasto"};context.Category.Add(category);}
        var transaction=new Transaction{AccountID=account.ID,Category=category,Amount=input.Amount,Date=input.Date.Date,Description=$"Devolución a {debt.Creditor}"};
        context.Transaction.Add(transaction);account.Balance-=input.Amount;
        var payment=new PersonalDebtPayment{AccountID=account.ID,Amount=input.Amount,Date=input.Date.Date,RequestKey=input.RequestKey,
            PlanID=plan?.ID,InterestPaid=interestPaid,PrincipalPaid=input.Amount-interestPaid};
        debt.Payments.Add(payment);debt.UpdatedAt=DateTime.UtcNow;
        if(plan!=null) {
            plan.Completed=true;
            if(input.Amount<plan.Amount)debt.Plans.Add(new(){Date=plan.Date.Date<DateTime.Today?DateTime.Today:plan.Date,
                Amount=plan.Amount-input.Amount,AccountID=plan.AccountID});
        }
        // A single SaveChanges persists cash, payment and plan atomically. RowVersion rejects competing writes.
        // Keep the new cash movement linked through its generated ID after EF resolves the relationship.
        payment.Transaction=transaction;
        var simulatedPlans=debt.Payments.ToList();
        foreach(var pending in debt.Plans.Where(p=>!p.Completed && p.Date.Date>=DateTime.Today).OrderBy(p=>p.Date)) {
            var available=PersonalDebtCalculator.Balance(debt,pending.Date,simulatedPlans).Total;
            if(available<=0){context.PersonalDebtPlan.Remove(pending);continue;}
            pending.Amount=Math.Min(pending.Amount,available);
            simulatedPlans.Add(new(){Date=pending.Date,Amount=pending.Amount});
        }
        if(PersonalDebtCalculator.Balance(debt,DateTime.Today).Total<=0)
            context.PersonalDebtPlan.RemoveRange(debt.Plans.Where(p=>!p.Completed));
        await context.SaveChangesAsync(ct);
        if(transactionScope!=null)await transactionScope.CommitAsync(ct);
    }
    public async Task Plan(int user,int debtId,int? planId,DateTime date,decimal amount,int accountId,bool remove,CancellationToken ct)
    {
        var debt=await Load(user,debtId,ct);
        var plan=planId.HasValue?debt.Plans.SingleOrDefault(p=>p.ID==planId && !p.Completed):null;
        if(planId.HasValue && plan==null)throw new ArgumentException("No se encontró el pago pendiente.");
        if(remove){context.PersonalDebtPlan.Remove(plan??throw new ArgumentException("Elegí un pago."));}
        else {
            await Account(user,accountId,ct);
            if(debt.Archived || date.Date<DateTime.Today || date.Date<debt.StartDate || amount<=0 || amount!=Math.Round(amount,2))
                throw new ArgumentException("Revisá fecha e importe del pago previsto.");
            if(plan==null){plan=new();debt.Plans.Add(plan);}
            plan.Date=date.Date;plan.Amount=amount;plan.AccountID=accountId;
            var simulated=debt.Payments.ToList();
            foreach(var row in debt.Plans.Where(p=>!p.Completed).OrderBy(p=>p.Date)){
                if(row.Amount>PersonalDebtCalculator.Balance(debt,row.Date,simulated).Total)throw new ArgumentException("La planificación supera el saldo de la deuda.");
                simulated.Add(new(){Date=row.Date,Amount=row.Amount});
            }
        }
        debt.UpdatedAt=DateTime.UtcNow;await context.SaveChangesAsync(ct);
    }
    public async Task<DebtSuggestion> Recommend(int user,int id,int accountId,decimal buffer,int horizon,CancellationToken ct)
    {
        var debt=await Load(user,id,ct);var funding=await Account(user,accountId,ct);
        var floor=await PersonalDebtLimits.MinimumBalanceAsync(context,funding,ct);
        if(buffer<floor || buffer>1000000000m || buffer!=Math.Round(buffer,2) || horizon is <7 or >90 || debt.Archived)
            throw new ArgumentException($"Usá un saldo mínimo desde {floor:N2} ARS y un horizonte de 7 a 90 días.");
        var start=DateTime.Today;var end=start.AddDays(horizon-1);
        async Task<List<(DateTime Date,decimal Balance)>> Project(List<DebtSuggestedPayment> plans) {
            var days=new List<(DateTime Date,decimal Balance)>();
            var replacement=new DebtCalendarPlanOverride(debt.ID,accountId,plans.Select(p=>new DebtCalendarPlan(p.Date,p.Amount)).ToList());
            for(var m=new DateTime(start.Year,start.Month,1);m<=end;m=m.AddMonths(1)){
                var calendar=await mediator.Send(new GetDailyBalancesQuery(user,m.Year,m.Month,accountId,replacement),ct);
                foreach(var day in calendar.Days){var date=DateTime.ParseExact(day.Date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                    if(date<start||date>end)continue;
                    var balance=day.AccountBalances.SingleOrDefault(a=>a.AccountId==accountId)?.Balance
                        ?? throw new ArgumentException("La cuenta no tiene saldo proyectado disponible.");
                    days.Add((date,balance));
                }
            }
            return days;
        }
        // Replace this debt's plan in memory, including its effect on overdraft charges. Never save a preview.
        var days=await Project(new());
        var suggested=PersonalDebtCalculator.Recommend(debt,days,buffer);
        var verified=days;
        var adjustedForOverdraft=false;
        for(var attempt=0; suggested.Count>0 && attempt<4; attempt++) {
            verified=await Project(suggested);
            var unsafeDays=verified.Where(day=>day.Balance<buffer && suggested.Any(p=>p.Date.Date<=day.Date)).ToList();
            if(unsafeDays.Count==0)break;
            adjustedForOverdraft=true;
            if(attempt==3){suggested.Clear();verified=days;break;}
            // Reduce earlier repayments by each observed shortfall, then verify all days again.
            var reductions=new List<(DateTime Date,decimal Amount)>();
            foreach(var day in unsafeDays){
                var shortage=buffer-day.Balance-reductions.Where(r=>r.Date<=day.Date).Sum(r=>r.Amount);
                for(var i=0;i<suggested.Count && shortage>0;i++) {
                    var p=suggested[i];if(p.Date.Date>day.Date)continue;
                    var reduction=Math.Min(p.Amount,shortage);
                    suggested[i]=p with {Amount=p.Amount-reduction};shortage-=reduction;
                    reductions.Add((p.Date.Date,reduction));
                }
            }
            suggested=suggested.Where(p=>p.Amount>0).ToList();
        }
        suggested=suggested.Select(p=>p with {MinimumBalanceAfter=verified.Where(d=>d.Date>=p.Date.Date).Min(d=>d.Balance)}).ToList();
        var simulated=debt.Payments.Concat(suggested.Select(p=>new PersonalDebtPayment{Date=p.Date,Amount=p.Amount}));
        var remaining=PersonalDebtCalculator.Balance(debt,end,simulated).Total;
        var notice=suggested.Count==0?"No hay margen proyectado para devolver dinero sin superar el saldo mínimo permitido.":"Propuesta verificada con los saldos diarios y los cargos por descubierto proyectados; confirmala para incorporarla al calendario.";
        if(adjustedForOverdraft)notice+=" Se ajustaron los importes para contemplar el costo adicional del descubierto.";
        if(days.Any(d=>d.Balance<buffer))notice+=" La proyección base ya baja del mínimo en algunos días; no se proponen devoluciones antes de esos compromisos.";
        if(debt.DueDate.HasValue && debt.DueDate.Value.Date<=end && PersonalDebtCalculator.Balance(debt,debt.DueDate.Value,simulated).Total>0)
            notice+=" El plazo indicado no se alcanza con el margen disponible.";
        var token=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {id,accountId,buffer,horizon,suggested,remaining,debt.UpdatedAt}))));
        return new(suggested,remaining,token,notice);
    }
    public async Task Accept(int user,int id,int account,decimal buffer,int horizon,string token,CancellationToken ct)
    {
        var result=await Recommend(user,id,account,buffer,horizon,ct);
        if(result.Token!=token)throw new ArgumentException("La proyección cambió. Volvé a calcular la recomendación antes de confirmar.");
        if(result.Payments.Count==0)throw new ArgumentException("No hay pagos recomendados para incorporar.");
        var debt=await Load(user,id,ct);
        context.PersonalDebtPlan.RemoveRange(debt.Plans.Where(p=>!p.Completed));
        foreach(var p in result.Payments)debt.Plans.Add(new(){Date=p.Date,Amount=p.Amount,AccountID=account});
        debt.SafetyBuffer=buffer;debt.AccountID=account;debt.UpdatedAt=DateTime.UtcNow;
        await context.SaveChangesAsync(ct);
    }
}
