using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SistemaGastos.Application.ViewModels;
using SistemaGastos.WebApp.Controllers;
internal static class AuthViewRegression
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(AuthController).Assembly.GetName().Name,EnvironmentName="Development"});
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(AuthController).Assembly);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        await using var app=builder.Build();
        app.MapControllerRoute("default","{controller=Auth}/{action=Login}/{id?}");
        var routes=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().ToList();
        async Task<string> Render(string actionName,object model)
        {
            using var scope=app.Services.CreateScope();var sp=scope.ServiceProvider;
            var endpoint=routes.First(e=>e.Metadata.GetMetadata<ControllerActionDescriptor>() is {ControllerName:"Auth"} d && d.ActionName==actionName);
            var descriptor=endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
            var http=new DefaultHttpContext{RequestServices=sp};http.Request.Scheme="https";http.Request.Host=new HostString("localhost");http.SetEndpoint(endpoint);
            var data=new RouteData();data.Values["controller"]="Auth";data.Values["action"]=actionName;
            var action=new ActionContext(http,data,descriptor);
            var view=sp.GetRequiredService<IRazorViewEngine>().GetView(null,"/Views/Auth/"+actionName+".cshtml",true);
            if(!view.Success)throw new Exception("Auth Razor view missing");
            using var writer=new StringWriter();
            var context=new ViewContext(action,view.View,new ViewDataDictionary(new EmptyModelMetadataProvider(),new ModelStateDictionary()){Model=model},new TempDataDictionary(http,sp.GetRequiredService<ITempDataProvider>()),writer,new HtmlHelperOptions());
            await view.View.RenderAsync(context);return writer.ToString();
        }
        var login=await Render("Login",new LoginVM());
        check(login.Contains("__RequestVerificationToken")&&login.Contains("method=\"post\""),"Real login Razor form includes CSRF token");
        check(login.Contains("maxlength=\"128\"")&&login.Contains("name=\"rememberMe\""),"Login view accepts policy length and submits remember choice");
        var reset=await Render("ResetPassword",new ResetPasswordVM{Token="fake-token",NewPassword="never-echo-password",ConfirmPassword="never-echo-password"});
        check(reset.Contains("__RequestVerificationToken")&&reset.Contains("minlength=\"12\""),"Real reset Razor form includes CSRF and password policy");
        check(!reset.Contains("never-echo-password"),"Password values are not echoed when rendering reset form");
    }
}
