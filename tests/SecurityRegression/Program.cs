using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SistemaGastos.WebApp.Services;
using System.Security.Claims;
using AutoMapper;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SistemaGastos;
using SistemaGastos.Application.Behaviors;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Auth.Commands;
using SistemaGastos.Application.Features.Auth.Queries;
using SistemaGastos.Application.Features.Auth.Handlers;
using SistemaGastos.Application.Features.Users.Commands;
using SistemaGastos.Application.Features.Users.Handlers;
using SistemaGastos.Application.Features.Transactions.Commands;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Features.Transactions.Handlers;
using SistemaGastos.Application.Features.TodoTasks.Handlers;
using SistemaGastos.Application.Features.Categories.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Handlers;
using SistemaGastos.Application.Features.FixedExpense.Commands;
using SistemaGastos.Application.Helpers;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.Mappings;
using SistemaGastos.Data;
using SistemaGastos.Domain.Models;
using SistemaGastos.Domain.Enums;
using SistemaGastos.WebApp.Controllers;
using SistemaGastos.Controllers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

int passed=0;
void Check(bool test,string label) { if(!test)throw new Exception(label);Console.WriteLine("PASS "+label);passed++; }
async Task Denied(Func<Task> action,string label){try{await action();throw new Exception("ALLOWED: "+label);}catch(UnauthorizedAccessException){Check(true,label);}}
string password="contraseña-de-prueba-2026";
var hash=SecurityHelper.HashPassword(password);
Check(hash.Length<=100 && hash!=SecurityHelper.HashPassword(password),"Salt random and hash fits existing database column");
Check(SecurityHelper.VerifyPassword(password,hash,out var upgrade)&&!upgrade,"PBKDF2 validates the correct password");
Check(!SecurityHelper.VerifyPassword("wrong",hash,out _),"PBKDF2 rejects wrong password");
Check(!SecurityHelper.VerifyPassword(password,"PBKDF2$999999999$x$x",out _),"Malformed or excessive hash work factor rejected");
var legacy=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("old"))).ToLowerInvariant();
Check(SecurityHelper.VerifyPassword("old",legacy,out upgrade)&&upgrade,"Legacy SHA256 recognized for upgrade");
try{SecurityHelper.HashPassword("short");throw new Exception("short allowed");}catch(FluentValidation.ValidationException){Check(true,"New credentials enforce server password length");}
await using var db=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).ConfigureWarnings(w=>w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
var a=new Login{ID=1,Username="alice",Email="alice@example.invalid",Password=hash,Active=true,EmailConfirmed=true,Role="User"};
var b=new Login{ID=2,Username="bob",Email="bob@example.invalid",Password=hash,Active=true,EmailConfirmed=true,Role="Admin"};
var cardA=new Account{ID=10,UserID=1,Login=a,Name="Visa A",Currency="ARS",Type=AccountType.TarjetaCredito,Balance=-100};
var cardB=new Account{ID=20,UserID=2,Login=b,Name="Visa B",Currency="ARS",Type=AccountType.TarjetaCredito,Balance=-200};
var bankA=new Account{ID=11,UserID=1,Login=a,Name="Bank A",Currency="ARS",Type=AccountType.Banco};
var cat=new Category{ID=1,Name="Compras",Type="Gasto",Icon="fa-solid fa-tag",Color="#123456"};
var personB=new Person{ID=2,UserID=2,Name="Private Bob",Active=true};
db.AddRange(a,b,cardA,cardB,bankA,cat,personB,new TodoTask{TaskId=5,UserID=2,Title="private task"},new CreditCardTransaction{ID=1,Account=cardA,Category=cat,Amount=100,Description="Own",TransactionDate=DateTime.Today},new CreditCardTransaction{ID=2,Account=cardB,Category=cat,Amount=200,Description="Other",TransactionDate=DateTime.Today});
await db.SaveChangesAsync(default);
var actor=new Actor(1); var mail=new Mail(); var template=new Template();
var users=new UserManagementHandler(db,mail,template,actor);
await Denied(()=>users.Handle(new ChangeUserPasswordCommand(2,password,"wrong"),default),"Service rejects arbitrary target for password");
await Denied(()=>users.Handle(new UpdateUserProfileCommand(2,"stolen@example.invalid",password,"https://example.invalid"),default),"Service rejects arbitrary target for email");
Check(!await users.Handle(new ChangeUserPasswordCommand(1,password,"wrong"),default),"Current password required");
Check(b.Password==hash&&b.Email=="bob@example.invalid","Victim account unchanged");
await Denied(()=>users.Handle(new SetUserRoleCommand(2,"User"),default),"Admin operations rejected in service for regular user");
var oldVersion=a.SessionVersion;
Check(await users.Handle(new ChangeUserPasswordCommand(1,"new-long-password-2026",password),default)&&a.SessionVersion!=oldVersion,"Own password change revokes old session version");
Check(await users.Handle(new UpdateUserProfileCommand(1,"newalice@example.invalid","new-long-password-2026","https://safe.example.invalid"),default)&&a.Email=="alice@example.invalid"&&a.PendingEmail=="newalice@example.invalid","Email change remains pending until confirmation");
var emailToken=mail.Body.Split("token=")[1];
var emailVersion=a.SessionVersion;
Check(await new ConfirmEmailHandler(db).Handle(new(emailToken),default)&&a.Email=="newalice@example.invalid"&&a.PendingEmail==null&&a.SessionVersion!=emailVersion,"Email confirmation applies pending address and revokes sessions");
Check(!await new ConfirmEmailHandler(db).Handle(new(emailToken),default),"Confirmation token cannot be replayed");
var forgot=new ForgotPasswordHandler(db,mail,template);
await forgot.Handle(new(a.Email,"https://safe.example.invalid"),default);
var resetToken=mail.Body.Split("token=")[1];
Check(a.ResetToken!=resetToken&&a.ResetToken==EmailConfirmationTokenHelper.Hash(resetToken),"Reset token stored only as hash");
a.ResetTokenExpiry=DateTime.UtcNow.AddMinutes(-1);await db.SaveChangesAsync(default);
var reset=new ResetPasswordHandler(db);
Check(!await reset.Handle(new(resetToken,password),default),"Expired reset token rejected");
a.ResetTokenExpiry=DateTime.UtcNow.AddMinutes(5);await db.SaveChangesAsync(default);oldVersion=a.SessionVersion;
Check(await reset.Handle(new(resetToken,password),default)&&a.SessionVersion!=oldVersion,"Valid reset updates password and revokes sessions");
Check(!await reset.Handle(new(resetToken,password),default),"Reset token single use");
a.Password=legacy;await db.SaveChangesAsync(default);
var login=new LoginUserHandler(db);
Check(await login.Handle(new("alice","old"),default)!=null&&a.Password.StartsWith("PBKDF2$"),"Login upgrades legacy short password without locking out owner");
for(int i=0;i<5;i++)await login.Handle(new("alice","wrong"),default);
Check(a.LockoutUntilUtc>DateTime.UtcNow&&await login.Handle(new("alice","old"),default)==null,"Repeated failures cause temporary account lockout");
a.LockoutUntilUtc=DateTime.UtcNow.AddSeconds(-1);await db.SaveChangesAsync(default);
Check(await login.Handle(new("alice","old"),default)!=null&&a.FailedLoginAttempts==0,"Lockout expires and successful login resets failure count");
var mapper=new MapperConfiguration(cfg=>cfg.AddProfile<MappingProfile>()).CreateMapper();
var form=new GetCreditCardTransactionFormHandler(db);
Check((await form.Handle(new(1,2),default)).Transaction==null,"Card form cannot read another user's transaction");
var create=new CreateBulkCreditCardTransactionsHandler(db,mapper,actor);
CreditCardTransactionDto dto=new(){AccountID=20,CategoryID=1,Amount=50,Description="attack",TransactionDate=DateTime.Today};
await Denied(()=>create.Handle(new([dto]),default),"Card create rejects foreign account");
await Denied(()=>create.Handle(new([dto with{AccountID=10,SharedWith=[new(2,100)]}]),default),"Card create rejects foreign person");
await Denied(()=>create.Handle(new([dto with{AccountID=11}]),default),"Card create rejects non-card account");
var update=new UpdateCreditCardTransactionHandler(db,mapper,actor);
var updateDto=new UpdateCreditCardTransactionDto(2,"attack",10,DateTime.Today,1,10,null,null,false);
Check(!await update.Handle(new(updateDto),default),"Card edit rejects victim transaction");
await Denied(()=>update.Handle(new(updateDto with{ID=1,AccountID=20}),default),"Card edit rejects foreign destination");
var delete=new DeleteTransactionsHandler(db,actor);
await Denied(()=>delete.Handle(new([1,2]),default),"Mixed-owner card deletion rejected atomically");
Check(await db.CreditCardTransaction.CountAsync()==2&&cardA.Balance==-100&&cardB.Balance==-200,"Denied operations do not mutate rows or balances");
Check(await create.Handle(new([dto with{AccountID=10,Description="own purchase"}]),default)&&cardA.Balance==-150,"Owned card creation still works");
Check(await update.Handle(new(updateDto with{ID=1,AccountID=10,Amount=80,Description="corrected"}),default)&&cardA.Balance==-130,"Owned card edit preserves balance calculation");
Check(await delete.Handle(new([1]),default)&&cardA.Balance==-50,"Owned card deletion reverses balance once");
Check(await new GetTaskByIdHandler(db,actor).Handle(new(5),default)==null,"Task form rejects foreign task");
await Denied(()=>new CreateFixedExpenseHandler(db).Handle(new CreateFixedExpenseCommand{UserID=1,AccountID=20,CategoryID=1,Name="attack",Amount=50,PaymentDay=1},default),"Fixed expense rejects foreign account relation");
await Denied(()=>new SaveCategoryHandler(db,actor).Handle(new(new SaveCategoryDto(1,"changed","Gasto",null,"fa-solid fa-tag","#123456")),default),"Global catalog requires Admin in service");
var logCapture = new LogCapture<PerformanceBehavior<LoginUserQuery,Login?>>();
db.Budget.Add(new Budget{ID=7,UserID=2,CategoryID=1,AmountLimit=999,PeriodMonth=11,PeriodYear=2026});await db.SaveChangesAsync(default);
Check((await new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetFormHandler(db,actor).Handle(new(7,11,2026),default)).BudgetData==null,"Budget edit form rejects foreign budget");
Check(await new SistemaGastos.Application.Features.Budgets.Handlers.GetBudgetDetailsHandler(db,null!,actor).Handle(new(7),default)==null,"Budget details cannot leak victim transactions");
var perf=new PerformanceBehavior<LoginUserQuery,Login?>(logCapture,db);
await perf.Handle(new("secret-user","DO-NOT-LOG-THIS"),async ct=>{await Task.Delay(520);return a;},default);
var data=(await db.PerformanceLog.SingleAsync()).RequestData;
Check(!data.Contains("DO-NOT-LOG")&&!data.Contains("secret-user")&&!data.Contains("Password")&&!logCapture.Text.Contains("DO-NOT-LOG")&&!logCapture.Text.Contains("secret-user"),"Slow-handler log stores no request secrets");
var logout=typeof(AuthController).GetMethod("Logout")!;
Check(logout.GetCustomAttribute<HttpPostAttribute>()!=null&&logout.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()!=null,"Logout requires POST and CSRF");
var loginAction=typeof(AuthController).GetMethods().Single(m=>m.Name=="Login"&&m.GetParameters().Length>0);
Check(loginAction.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>()==null&&loginAction.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()!=null,"Login requires CSRF");
foreach(var name in new[]{"Save","Delete","GetCategoryForm"})Check(typeof(CategoryController).GetMethod(name)!.GetCustomAttributes<AuthorizeAttribute>().Any(x=>x.Roles=="Admin"),"Category "+name+" enforces Admin at endpoint");
// Real controller boundary ignores a forged user identifier, before reaching the guarded service.
var mediator=DispatchProxy.Create<IMediator,CaptureProxy>();var capture=(CaptureProxy)(object)mediator;
var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:PublicBaseUrl"]="https://safe.example.invalid"}).Build();
var controller=new UsersController(mediator,actor,config){ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext()}};
await controller.UpdatePassword(new SistemaGastos.Application.ViewModels.ChangePasswordVM{UserID=2,CurrentPassword="current",NewPassword=password});
Check(capture.Request is ChangeUserPasswordCommand{UserId:1,CurrentPassword:"current"},"HTTP password boundary derives user ID from session");
await controller.UpdateInfo(new SistemaGastos.Application.ViewModels.UserVM{ID=2,CurrentPassword="current",Email="target@example.invalid"});
Check(capture.Request is UpdateUserProfileCommand{Id:1,CurrentPassword:"current"},"HTTP email boundary derives user ID from session");
var context=new DefaultHttpContext();context.Request.Host=new HostString("evil.example.invalid");
Check(PublicUrlHelper.GetBaseUrl(context,config)=="https://safe.example.invalid","Trusted public base URL ignores Host header");
var emptyConfig=new ConfigurationBuilder().Build();
context.RequestServices=new ServiceCollection().AddSingleton<IHostEnvironment>(new TestEnvironment()).BuildServiceProvider();
try{PublicUrlHelper.GetBaseUrl(context,emptyConfig);throw new Exception("Host trusted");}catch(InvalidOperationException){Check(true,"Development still rejects attacker-controlled external Host");}
context.Request.Host=new HostString("localhost",7037);context.Request.Scheme="https";
Check(PublicUrlHelper.GetBaseUrl(context,emptyConfig)=="https://localhost:7037","Local links work without configuring a public domain");
var now=DateTimeOffset.UtcNow;
ClaimsPrincipal Principal(string version,long started)=>new(new ClaimsIdentity(new[]{new Claim(ClaimTypes.Role,"User"),new Claim("SessionVersion",version),new Claim("SessionStartedUtc",started.ToString())},"Cookies"));
var valid=Principal("current",now.ToUnixTimeSeconds());
Check(SessionSecurity.IsCurrent(valid,true,false,"User","current",now),"Valid session accepted");
Check(!SessionSecurity.IsCurrent(valid,true,false,"User","changed",now),"Password/permission session version change revokes cookie");
Check(!SessionSecurity.IsCurrent(valid,false,false,"User","current",now)&&!SessionSecurity.IsCurrent(valid,true,true,"User","current",now),"Disabled/deleted accounts cannot keep sessions");
Check(!SessionSecurity.IsCurrent(Principal("current",now.AddHours(-13).ToUnixTimeSeconds()),true,false,"User","current",now),"Absolute session lifetime cannot slide indefinitely");
Check(!SessionSecurity.IsCurrent(valid,true,false,"Admin","current",now),"Role mismatch rejects stale cookie");
Check(SafeErrorHelper.Message(new InvalidOperationException("secret SQL connection"))!.Contains("secret")==false,"Infrastructure exceptions do not reveal details");
await using(var schema=new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=localhost;Database=SecurityFixture;Integrated Security=True;TrustServerCertificate=True").Options))
{
    var migrations=schema.Database.GetMigrations().ToList();
    Check(migrations.Contains("20261126090000_AuthenticationSecurity"),"Security migration is discoverable without connecting to SQL");
    var migrator=schema.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
    var previous=migrations[migrations.IndexOf("20261126090000_AuthenticationSecurity")-1];
    var script=migrator.GenerateScript(previous,"20261126090000_AuthenticationSecurity");
    Check(script.Contains("PendingEmail")&&script.Contains("SessionVersion")&&script.Contains("Redacted")&&script.Contains("ResetToken"),"Offline migration script includes columns, historic payload redaction and token invalidation");
    Check(!schema.Database.HasPendingModelChanges(),"Migration snapshot matches current model");
}
await AuthViewRegression.RunAsync(Check);
Console.WriteLine($"SECURITY: {passed} assertions passed; no application server, ports, real DB or real email used.");

sealed class Actor(int id):ICurrentUserService { public int? UserId=>id;public string? Username=>"alice";public bool IsAuthenticated=>true;public bool IsAdmin=>false; }
sealed class Mail:IEmailSender { public string Body="";public Task SendEmailAsync(string email,string subject,string message){Body=message;return Task.CompletedTask;} }
sealed class Template:IEmailTemplateHelper { public Task<string> GetTemplateAsync(string name,Dictionary<string,string> replacements)=>Task.FromResult(replacements.GetValueOrDefault("LinkConfirmacion")??replacements["LinkRecuperacion"]); }

public class CaptureProxy:DispatchProxy { public object? Request; protected override object? Invoke(MethodInfo? method,object?[]? args){Request=args![0];return Task.FromResult(false);} }
sealed class TestEnvironment:IHostEnvironment {public string EnvironmentName{get;set;}="Development";public string ApplicationName{get;set;}="test";public string ContentRootPath{get;set;}=".";public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider{get;set;}=new Microsoft.Extensions.FileProviders.NullFileProvider();}

sealed class LogCapture<T>:Microsoft.Extensions.Logging.ILogger<T> { public string Text="";public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level)=>true;public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level,Microsoft.Extensions.Logging.EventId id,TState state,Exception? error,Func<TState,Exception?,string> format)=>Text+=format(state,error); }
