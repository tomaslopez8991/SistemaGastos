using SistemaGastos.Application.ViewModels;
using SistemaGastos.WebApp.Services;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SistemaGastos.Application.Features.Auth.Commands;
using SistemaGastos.Application.Features.Auth.Queries;
using SistemaGastos.Application.Interfaces;
using System.Security.Claims;

namespace SistemaGastos.WebApp.Controllers;

public class AuthController(
    IMediator mediator,
    ITurnstileService turnstileService,
    IConfiguration configuration) : Controller
{
    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login()
    {
        if (User.Identity!.IsAuthenticated) return RedirectToAction("Index", "Home");
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Login(string username, string password, bool rememberMe = false)
    {
        var usuario = await mediator.Send(new LoginUserQuery(username, password));

        if (usuario != null && !usuario.EmailConfirmed)
        {
            Response.StatusCode = 422;
            ViewBag.ToastType = "warning";
            ViewBag.ToastMessage = "Confirmá tu correo electrónico antes de iniciar sesión.";
            return View();
        }

        if (usuario != null && usuario.Active)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, usuario.Username),
                new("Id", usuario.ID.ToString()),
                new("SessionVersion", usuario.SessionVersion),
                new("SessionStartedUtc", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString())
            };

            if (!string.IsNullOrWhiteSpace(usuario.Email))
                claims.Add(new Claim(ClaimTypes.Email, usuario.Email));

            if (!string.IsNullOrWhiteSpace(usuario.Role))
                claims.Add(new Claim(ClaimTypes.Role, usuario.Role));

            var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var authProperties = new AuthenticationProperties { IsPersistent = rememberMe };

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(claimsIdentity),
                authProperties);

            TempData["ToastType"] = "success";
            TempData["ToastMessage"] = $"¡Bienvenido de nuevo, {usuario.Username}!";
            TempData["ShowLoginNotifications"] = true;

            return RedirectToAction("Index", "Home");
        }

        Response.StatusCode = 422;

        ViewBag.ToastType = "error";
        ViewBag.ToastMessage = "Usuario o contraseña incorrectos.";

        return View();
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Register()
    {
        if (User.Identity!.IsAuthenticated) return RedirectToAction("Index", "Home");
        ViewBag.TurnstileEnabled = configuration.GetValue<bool>("BotProtection:Turnstile:Enabled");
        ViewBag.TurnstileSiteKey = configuration["BotProtection:Turnstile:SiteKey"];
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("registration")]
    public async Task<IActionResult> Register(RegisterUserCommand command, string? turnstileToken)
    {
        try
        {
            if (!ModelState.IsValid) return Json(new { success = false, message = "Datos inválidos" });

            var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString();
            if (!await turnstileService.ValidateAsync(turnstileToken, remoteIp, HttpContext.RequestAborted))
                return Json(new { success = false, message = "No pudimos validar la solicitud. Intentá nuevamente." });

            var originUrl = PublicUrlHelper.GetBaseUrl(HttpContext, configuration);
            await mediator.Send(command with { OriginUrl = originUrl });
            return Json(new { success = true });
        }
        catch (InvalidOperationException ex)
        {
            return Json(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
        catch
        {
            Response.StatusCode = 500;
            return Json(new { success = false, message = "No pudimos completar el registro. Intentá nuevamente." });
        }
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> ConfirmEmail(string? token)
    {
        var confirmed = !string.IsNullOrWhiteSpace(token) &&
                        await mediator.Send(new ConfirmEmailCommand(token));

        TempData["ToastType"] = confirmed ? "success" : "error";
        TempData["ToastMessage"] = confirmed
            ? "Tu correo fue confirmado. Ya podés iniciar sesión."
            : "El enlace de confirmación no es válido o ya venció.";
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ResendConfirmation() => View();

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("confirmation-email")]
    public async Task<IActionResult> ResendConfirmation(string email)
    {
        if (!string.IsNullOrWhiteSpace(email))
        {
            var originUrl = PublicUrlHelper.GetBaseUrl(HttpContext, configuration);
            await mediator.Send(new ResendConfirmationEmailCommand(email, originUrl));
        }

        ViewBag.SuccessMessage = "Si el correo corresponde a una cuenta pendiente, enviamos un nuevo enlace de confirmación.";
        return View();
    }

    // --- FORGOT PASSWORD ---

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("auth-recovery")]
    public async Task<IActionResult> ForgotPassword(string email)
    {
        if (!string.IsNullOrWhiteSpace(email) && email.Length <= 100)
            await mediator.Send(new ForgotPasswordCommand(email, PublicUrlHelper.GetBaseUrl(HttpContext, configuration)));

        ViewData["successLogin"] = "Si el correo existe, enviamos las instrucciones.";
        return View();
    }

    [HttpGet, AllowAnonymous]
    public IActionResult ResetPassword(string? token)
        => View(new ResetPasswordVM { Token = token?.Length <= 128 ? token : "" });

    [HttpPost, AllowAnonymous, ValidateAntiForgeryToken, EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> ResetPassword(ResetPasswordVM model)
    {
        if (!ModelState.IsValid) return View(model);
        var changed = await mediator.Send(new ResetPasswordCommand(model.Token, model.NewPassword));
        if (!changed) { ModelState.AddModelError("", "El enlace no es válido o venció. Solicitá uno nuevo."); return View(model); }
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["ToastType"] = "success"; TempData["ToastMessage"] = "Contraseña actualizada. Iniciá sesión nuevamente.";
        return RedirectToAction(nameof(Login));
    }

    // --- LOGOUT ---

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

        HttpContext.Session.Clear();
        TempData.Clear();

        TempData["ToastType"] = "info";
        TempData["ToastMessage"] = "Sesión cerrada correctamente.";

        return RedirectToAction("Login");
    }
}
