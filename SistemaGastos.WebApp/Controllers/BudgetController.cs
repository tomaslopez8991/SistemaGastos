using MediatR;
using Microsoft.AspNetCore.Authorization;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Budgets.Commands;
using SistemaGastos.Application.Features.Budgets.Queries;

namespace SistemaGastos.Controllers;

[Authorize]
public class BudgetController(IMediator mediator, ICurrentUserService currentUser) : Controller
{
    public async Task<IActionResult> GetBudgetTab(int month, int year, bool compact = false)
    {
        var userId = currentUser.UserId ?? 0;
        if (userId == 0) return RedirectToAction("Index", "Login");

        ViewBag.CurrentMonth = month;
        ViewBag.CurrentYear = year;
        ViewBag.DateLabel = new DateTime(year, month, 1).ToString("MMMM yyyy").ToUpper();

        var model = await mediator.Send(new GetBudgetTabQuery(userId, month, year, IncludeInformationalCategories: !compact));
        return PartialView(compact ? "_BudgetCalendarSummary" : "_BudgetCards", model);
    }

    [HttpGet]
    public async Task<IActionResult> GetBudgetForm(int? id, int? month, int? year)
    {
        int m = month ?? DateTime.Now.Month;
        int y = year ?? DateTime.Now.Year;

        var result = await mediator.Send(new GetBudgetFormQuery(id, m, y));
        if (id.HasValue && result.BudgetData == null) return NotFound();

        ViewBag.Categories = result.Categories
            .Select(c => new SelectListItem { Value = c.ID.ToString(), Text = c.Name })
            .ToList();

        var budgetModel = result.BudgetData ?? new Budget { PeriodMonth = result.Month, PeriodYear = result.Year };
        return PartialView("_BudgetForm", budgetModel);
    }

    [HttpPost]
    public async Task<IActionResult> Save([FromBody] SaveBudgetDto dto)
    {
        if (!ModelState.IsValid)
        {
            var errors = string.Join("; ", ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage));
            return Json(new { success = false, message = "Datos inválidos: " + errors });
        }

        try
        {
            var userId = currentUser.UserId ?? 0;
            if (userId == 0) return Json(new { success = false, message = "La sesión ha expirado." });

            var saved = await mediator.Send(new SaveBudgetCommand(dto, userId));
            return Json(new { success = saved, message = saved ? "Guardado" : "No se encontró el presupuesto." });
        }
        catch (InvalidOperationException ex)
        {
            return Json(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
        catch
        {
            return Json(new { success = false, message = "Error interno al guardar el presupuesto." });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Delete([FromBody] DeleteBudgetDto dto)
    {
        var userId = currentUser.UserId ?? 0;
        if (userId == 0) return Unauthorized();
        var deleted = await mediator.Send(new DeleteBudgetCommand(dto.ID, userId, dto.PeriodMonth, dto.PeriodYear));
        return Json(new { success = deleted, message = deleted ? "Eliminado" : "El presupuesto no pertenece al mes seleccionado o ya no existe." });
    }

    [HttpPost]
    public async Task<IActionResult> CloneFromPreviousMonth(int targetMonth, int targetYear)
    {
        var userId = currentUser.UserId ?? 0;
        if (userId == 0) return Json(new { success = false, message = "La sesión ha expirado." });

        var result = await mediator.Send(new CloneFromPreviousMonthCommand(targetMonth, targetYear, userId));
        return result
            ? Json(new { success = true })
            : Json(new { success = false, message = "No hay nada que copiar del mes anterior." });
    }

    [HttpGet]
    public async Task<IActionResult> GetCalendar(int year, int month)
    {
        var userId = currentUser.UserId ?? 0;
        if (userId == 0) return Unauthorized();
        if (year < 1900 || year > 9998 || month is < 1 or > 12) return BadRequest();
        var budgets = await mediator.Send(new GetBudgetTabQuery(userId, month, year));
        return Json(new { year, month, budgets = budgets.Select(b => new {
            id = b.ID, categoryName = b.CategoryName, limit = b.Limit, spent = b.Spent,
            remaining = b.Remaining, percentage = b.PercentageVisual, distributionMode = b.DistributionMode,
            dailyAvailable = b.DailyAvailable
        }) });
    }

    [HttpGet]
    public async Task<IActionResult> GetDetails(int id)
    {
        var result = await mediator.Send(new GetBudgetDetailsQuery(id));
        if (result == null) return NotFound();

        ViewBag.CategoryName = result.CategoryName;
        ViewBag.Period = result.Period;

        return PartialView("_BudgetDetails", result.Items);
    }
}
