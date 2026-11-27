using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authorization;
using SistemaGastos.Controllers;

try {
var redirect = new TransactionController(null!,null!).Index() as RedirectToActionResult;
if(redirect?.ControllerName!="TmpTransaction" || redirect.ActionName!="Index" || (string?)redirect.RouteValues?["view"]!="list")throw new Exception("Legacy index must redirect to the planning list.");
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(TransactionController).Assembly.GetName().Name,EnvironmentName="Development"});
builder.Services.AddControllersWithViews().AddApplicationPart(typeof(TransactionController).Assembly);
await using var app=builder.Build();
app.MapControllerRoute("default","{controller=Auth}/{action=Login}/{id?}");
var endpoints=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().ToList();
var aliases=endpoints.Where(e=>e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>() is {ControllerName:"Transaction",ActionName:"Index"}).ToList();
foreach(var path in new[]{"","Index","Transaction","Transaction/Index"})
 if(!aliases.Any(e=>(e.RoutePattern.RawText??"").Trim('/')==path))throw new Exception("Missing legacy index alias: "+path);
if(aliases.Any(e=>e.Metadata.GetMetadata<AuthorizeAttribute>()==null))throw new Exception("Index aliases must keep authentication.");
if(!endpoints.Any(e=>e.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>() is {ControllerName:"TmpTransaction",ActionName:"Index"}))throw new Exception("Unified destination is missing.");
Console.WriteLine("PASS Legacy index aliases retain authorization and redirect to the existing unified planning-list action");
Console.WriteLine("PASS Endpoint metadata inspected without starting a server or binding ports");
await BudgetInformationalViewRegression.RunAsync(app.Services,args.Contains("--fixture"));
} catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}
