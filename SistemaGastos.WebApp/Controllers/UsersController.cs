using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Users.Commands;
using SistemaGastos.Application.Features.Users.Queries;
using SistemaGastos.WebApp.Services;

namespace SistemaGastos.Controllers;

[Authorize]
public class UsersController(IMediator mediator, ICurrentUserService currentUser, IConfiguration configuration) : Controller
{
    // GET: Mi Perfil
    public async Task<IActionResult> Profile()
    {
        var username = currentUser.Username;
        var user = await mediator.Send(new GetUserProfileQuery(username));

        if (user == null) return RedirectToAction("Login", "Auth");

        var model = new UserVM
        {
            ID = user.ID,
            Username = user.Username,
            Email = user.Email,
            Role = user.Role
        };

        return View(model);
    }

    // POST: Actualizar Info
    [HttpPost]
    [EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> UpdateInfo([FromBody] UserVM data)
    {
        var resultado = await mediator.Send(new UpdateUserProfileCommand(currentUser.UserId ?? 0, data.Email, data.CurrentPassword, PublicUrlHelper.GetBaseUrl(HttpContext, configuration)));
        return Json(new { success = resultado, message = resultado ? "Confirmá el cambio desde el correo enviado a la nueva dirección." : "No pudimos verificar los datos. Revisá tu contraseña actual." });
    }

    // POST: Cambiar Password
    [HttpPost]
    [EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> UpdatePassword([FromBody] ChangePasswordVM data)
    {
        var resultado = await mediator.Send(new ChangeUserPasswordCommand(currentUser.UserId ?? 0, data.NewPassword, data.CurrentPassword));
        if (resultado) await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Json(new { success = resultado, message = resultado ? "Contraseña actualizada." : "Revisá tu contraseña actual." });
    }

    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Index()
    {
        var users = await mediator.Send(new GetAllUsersQuery(currentUser.Username));
        return View(users);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SetStatus(int id, bool active)
    {
        if (id == currentUser.UserId) return BadRequest(new { success = false, message = "No podés modificar tu propia cuenta." });
        var result = await mediator.Send(new ToggleUserStatusCommand(id, active));
        return result
            ? Json(new { success = true })
            : BadRequest(new { success = false, message = active ? "El usuario debe confirmar su correo antes de activarse." : "No se pudo actualizar el usuario." });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SetRole(int id, string role)
    {
        if (id == currentUser.UserId) return BadRequest(new { success = false, message = "No podés modificar tu propio rol." });
        var result = await mediator.Send(new SetUserRoleCommand(id, role));
        return result
            ? Json(new { success = true })
            : BadRequest(new { success = false, message = "No se pudo actualizar el rol." });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SetDeleted(int id, bool deleted)
    {
        if (id == currentUser.UserId) return BadRequest(new { success = false, message = "No podés dar de baja tu propia cuenta." });
        var result = await mediator.Send(new SetUserDeletedCommand(id, deleted));
        return result
            ? Json(new { success = true })
            : BadRequest(new { success = false, message = "No se pudo actualizar el usuario." });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ResendConfirmation(int id)
    {
        var originUrl = PublicUrlHelper.GetBaseUrl(HttpContext, configuration);
        var result = await mediator.Send(new ResendUserConfirmationCommand(id, originUrl));
        return result
            ? Json(new { success = true })
            : BadRequest(new { success = false, message = "El usuario ya está confirmado o no está disponible." });
    }

    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        return RedirectToAction("ForgotPassword", "Auth");
    }

    [AllowAnonymous]
    public IActionResult Register()
    {
        return RedirectToAction("Register", "Auth");
    }
}
