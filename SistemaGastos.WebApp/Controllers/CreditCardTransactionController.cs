using MediatR;
using Microsoft.AspNetCore.Authorization;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.Transactions.Commands;
using SistemaGastos.Application.Features.Transactions.Queries;
using SistemaGastos.Application.Features.CreditCardTransactions.Queries;
using SistemaGastos.Application.Features.CreditCardTransactions.Commands;
using SistemaGastos.Application.Features.FixedExpense.Commands;

namespace SistemaGastos.Controllers;

[Authorize]
public class CreditCardTransactionController(IMediator mediator, ICurrentUserService currentUser) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var userId = currentUser.UserId ?? 0;
        var today = DateTime.Today;
        await mediator.Send(new SyncCreditCardFixedExpensesCommand(userId, today.Year, today.Month));
        var viewModel = await mediator.Send(new GetCreditCardIndexQuery(userId));
        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([FromBody] List<CreditCardTransactionDto> dtos)
    {
        if (!currentUser.IsAuthenticated)
            return Json(new { success = false, message = "Sesión expirada" });

        if (!ModelState.IsValid || dtos.Count == 0)
        {
            var errors = ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .Distinct();
            return Json(new { success = false, message = string.Join("<br/>", errors) });
        }

        try
        {
            await mediator.Send(new CreateBulkCreditCardTransactionsCommand(dtos));
            return Json(new { success = true });
        }
        catch (Exception ex)
        {
            return Json(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
    }

    [HttpPut]
    public async Task<IActionResult> Edit([FromBody] UpdateCreditCardTransactionDto dto)
    {
        if (!ModelState.IsValid) return Json(new { success = false, message = "Datos inválidos" });

        try
        {
            var success = await mediator.Send(new UpdateCreditCardTransactionCommand(dto));
            return success
                ? Json(new { success = true })
                : Json(new { success = false, message = "No se encontró la transacción" });
        }
        catch (Exception ex) { return Json(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) }); }
    }

    [HttpDelete]
    public async Task<IActionResult> Delete([FromBody] List<long> ids)
    {
        try
        {
            var today = DateTime.Today;
            await mediator.Send(new SyncCreditCardFixedExpensesCommand(currentUser.UserId ?? 0, today.Year, today.Month));
            var success = await mediator.Send(new DeleteTransactionsCommand(ids));
            return Json(new { success = success });
        }
        catch (Exception ex) { return Json(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) }); }
    }

    [HttpGet]
    public async Task<IActionResult> GetDatosTransaccionesTC(
        int limit = 10, int offset = 0, string keyword = "", int? categoryID = null,
        string? categoryName = null, int? personID = null, int? installments = null,
        bool? fixedType = null, DateTime? dateFrom = null, DateTime? dateTo = null, int? accountID = null)
    {
        try
        {
            var result = await mediator.Send(new GetCreditCardTransactionsQuery(
                keyword, limit, offset, categoryID, categoryName, personID, installments,
                fixedType, dateFrom, dateTo, accountID));
            return Json(new { results = result.Results, total = result.Total, totals = result.Totals });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetTransactionForm(int? id)
    {
        var userId = currentUser.UserId ?? 0;
        var result = await mediator.Send(new GetCreditCardTransactionFormQuery(userId, id));

        if (id.HasValue && result.Transaction == null) return NotFound();

        ViewBag.CreditCards = result.CreditCards
            .Select(a => new SelectListItem { Value = a.ID.ToString(), Text = a.Name })
            .ToList();

        ViewBag.Categories = new SelectList(result.Categories, "ID", "Name");
        ViewBag.Persons = result.Persons ?? new List<SistemaGastos.Application.DTOs.PersonDropdownDto>();

        var accountsList = new List<SelectListItem>();
        foreach (var currency in result.Accounts.Select(a => a.Currency).Distinct())
        {
            var group = new SelectListGroup { Name = currency };
            foreach (var acc in result.Accounts.Where(a => a.Currency == currency))
                accountsList.Add(new SelectListItem { Value = acc.ID.ToString(), Text = acc.Name, Group = group });
        }
        ViewBag.Accounts = accountsList;

        var model = result.Transaction ?? new CreditCardTransaction { TransactionDate = DateTime.Now };
        return PartialView("_CreditCardTransactionForm", model);
    }

    [HttpGet]
    public async Task<IActionResult> GetMultipleForm()
    {
        var userId = currentUser.UserId ?? 0;
        var result = await mediator.Send(new GetMultipleCreditCardFormQuery(userId));

        var accountsList = new List<SelectListItem>();
        foreach (var currency in result.Accounts.Select(a => a.Currency).Distinct())
        {
            var group = new SelectListGroup { Name = currency };
            foreach (var acc in result.Accounts.Where(a => a.Currency == currency))
                accountsList.Add(new SelectListItem { Value = acc.ID.ToString(), Text = acc.Name, Group = group });
        }
        ViewBag.Accounts = accountsList;
        ViewBag.Categories = new SelectList(result.Categories, "ID", "Name");
        ViewBag.DefaultDate = DateTime.Now.ToString("yyyy-MM-dd");

        return PartialView("_MultipleCreditCardTransactionForm");
    }

    [HttpGet]
    public async Task<IActionResult> GetTotals()
    {
        var userId = currentUser.UserId ?? 0;
        var result = await mediator.Send(new GetCreditCardTotalsQuery(userId));

        return Json(new
        {
            totalArs = result.TotalArs,
            totalUsd = result.TotalUsd,
            fijoArs = result.FixedArs,
            fijoUsd = result.FixedUsd,
            varArs = result.VariableArs,
            varUsd = result.VariableUsd
        });
    }

    [HttpGet]
    public async Task<IActionResult> GetCategoryBreakdown()
    {
        var userId = currentUser.UserId ?? 0;
        var result = await mediator.Send(new GetCreditCardCategoryBreakdownQuery(userId));
        return Json(result);
    }

    [HttpPost]
    [RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<IActionResult> CompareStatement(IFormFile file, int accountID)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is null)
            return Unauthorized(new { success = false, message = "Sesión expirada." });
        if (file is null || file.Length == 0)
            return BadRequest(new { success = false, message = "Seleccioná un archivo Excel." });
        if (file.Length > 5 * 1024 * 1024)
            return BadRequest(new { success = false, message = "El archivo no puede superar los 5 MB." });
        if (!Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { success = false, message = "El archivo debe tener formato .xlsx." });

        try
        {
            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, HttpContext.RequestAborted);
            var result = await mediator.Send(new CompareCreditCardStatementQuery(
                currentUser.UserId.Value, accountID, stream.ToArray()), HttpContext.RequestAborted);
            return Json(new { success = true, data = result });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyStatement([FromBody] ApplyCreditCardStatementRequest request)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is null)
            return Unauthorized(new { success = false, message = "Sesión expirada." });

        try
        {
            var result = await mediator.Send(new ApplyCreditCardStatementCommand(
                currentUser.UserId.Value,
                request.AccountID,
                request.CategoryID,
                request.Items), HttpContext.RequestAborted);
            return Json(new
            {
                success = true,
                data = result,
                message = $"Conciliación aplicada: {result.Created} agregado(s) y {result.Updated} actualizado(s)."
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { success = false, message = SistemaGastos.Application.Helpers.SafeErrorHelper.Message(ex) });
        }
    }
}

public record ApplyCreditCardStatementRequest(
    int AccountID,
    int CategoryID,
    List<CreditCardStatementApplyItemDto> Items);
