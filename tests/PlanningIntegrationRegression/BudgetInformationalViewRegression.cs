using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SistemaGastos.Application.ViewModels;
internal static class BudgetInformationalViewRegression
{
    public static async Task RunAsync(IServiceProvider services,bool fixtures){
        using var scope=services.CreateScope();var sp=scope.ServiceProvider;
        var http=new DefaultHttpContext{RequestServices=sp};
        var action=new ActionContext(http,new RouteData(),new ActionDescriptor());
        var engine=sp.GetRequiredService<IRazorViewEngine>();
        async Task<string> Render(List<BudgetStatusViewModel> model){
            var view=engine.GetView(null,"/Views/Budget/_BudgetCards.cshtml",false);
            if(!view.Success)throw new Exception("Budget view missing: "+string.Join(",",view.SearchedLocations));
            using var writer=new StringWriter();
            var data=new ViewDataDictionary<List<BudgetStatusViewModel>>(new EmptyModelMetadataProvider(),new ModelStateDictionary()){Model=model};
            var context=new ViewContext(action,view.View,data,new TempDataDictionary(http,sp.GetRequiredService<ITempDataProvider>()),writer,new HtmlHelperOptions());
            await view.View.RenderAsync(context);return writer.ToString();
        }
        var model=new List<BudgetStatusViewModel>{new(){ID=1,CategoryId=1,CategoryName="Comidas",CategoryColor="#008899",CategoryIcon="fa-solid fa-utensils",Limit=550000,Spent=254270},
            new(){IsInformational=true,CategoryId=2,CategoryName="Servicios",CategoryColor="#3388dd",CategoryIcon="fa-solid fa-house",Spent=75000},
            new(){IsInformational=true,CategoryId=3,CategoryName="Préstamos",CategoryColor="#9944bb",CategoryIcon="fa-solid fa-coins",Spent=207420.48m}};
        var html=await Render(model);var info=html[html.IndexOf("<section")..];
        if(!html.Contains("data-budget-count=\"1\"") || !info.Contains("Sólo vista") || !info.Contains("Servicios") || info.Contains("onclick=") || info.Contains("progress-bar"))
            throw new Exception("Informational cards must be read-only and excluded from the budget count");
        var onlyInfo=await Render(model.Where(b=>b.IsInformational).ToList());
        if(!onlyInfo.Contains("data-budget-count=\"0\"") || !onlyInfo.Contains("budget-informational"))throw new Exception("Read-only spending must remain visible with no configured budget");
        Console.WriteLine("PASS Budget Razor view keeps informational cards separate from counters, progress, limits and edit/delete actions");
        if(fixtures){Directory.CreateDirectory(".dotnet-codex/budget-info-preview");await File.WriteAllTextAsync(".dotnet-codex/budget-info-preview/cards.html",html);}
    }
}
