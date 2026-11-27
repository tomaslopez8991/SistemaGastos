using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.Features.Budgets.Queries;
using SistemaGastos.Application.Interfaces;
using SistemaGastos.Application.ViewModels;
using SistemaGastos.Application.Helpers;

namespace SistemaGastos.Application.Features.Budgets.Handlers;

public class GetBudgetTabHandler(IApplicationDbContext context, IDolarService dolarService)
    : IRequestHandler<GetBudgetTabQuery, List<BudgetStatusViewModel>>
{
    public async Task<List<BudgetStatusViewModel>> Handle(GetBudgetTabQuery request, CancellationToken cancellationToken)
    {
        // EF Core DbContext no es thread-safe: queries secuenciales
        var budgets = await context.Budget
            .Include(b => b.Category)
            .Where(b => b.UserID == request.UserId && b.PeriodMonth == request.Month && b.PeriodYear == request.Year)
            .ToListAsync(cancellationToken);

        var rate = await dolarService.GetDolarBolsaAsync();
        var cashExpenses = await context.Transaction
            .AsNoTracking()
            .Where(t => t.Account.UserID == request.UserId && t.Date.Month == request.Month && t.Date.Year == request.Year
                && (t.Category.Type == "Gasto" || t.Category.Type == "Salidas") && (t.FixedExpenseID == null || t.FixedExpense.CreditCardAccountID == null))
            .Select(t => new { t.CategoryID, CategoryName=t.Category.Name, CategoryIcon=t.Category.Icon, CategoryColor=t.Category.Color, Amount = (t.Account.Currency == "USD" || t.Account.Currency == "USDT") ? t.Amount * rate : t.Amount })
            .ToListAsync(cancellationToken);

        var cardExpenses = await context.CreditCardTransaction
            .AsNoTracking()
            .Include(t => t.Account)
            .Where(t => t.Account.UserID == request.UserId && t.TransactionDate.Month == request.Month && t.TransactionDate.Year == request.Year)
            .Where(t => t.Category.Type == "Gasto" || t.Category.Type == "Salidas")
            .Select(t => new { t.CategoryID, CategoryName=t.Category.Name, CategoryIcon=t.Category.Icon, CategoryColor=t.Category.Color, Amount = (t.Account.Currency == "USD" || t.Account.Currency == "USDT") ? t.Amount * rate : t.Amount })
            .ToListAsync(cancellationToken);

        var now = DateTime.Now;
        int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);
        var model = new List<BudgetStatusViewModel>();

        foreach (var b in budgets)
        {
            var spentCash = cashExpenses.Where(t => t.CategoryID == b.CategoryID).Sum(t => t.Amount);
            var spentCard = cardExpenses.Where(t => t.CategoryID == b.CategoryID).Sum(t => t.Amount);
            decimal totalSpent = spentCash + spentCard;

            decimal projected = totalSpent;
            bool showAlert = false;
            decimal deviation = 0;

            if (request.Month == now.Month && request.Year == now.Year && now.Day > 1)
            {
                decimal dailyAverage = totalSpent / now.Day;
                projected = dailyAverage * daysInMonth;

                if (projected > b.AmountLimit && totalSpent <= b.AmountLimit)
                {
                    showAlert = true;
                    deviation = projected - b.AmountLimit;
                }
            }

            model.Add(new BudgetStatusViewModel
            {
                ID = b.ID,
                CategoryId = b.CategoryID,
                CategoryName = b.Category.Name,
                CategoryIcon = b.Category.Icon ?? "fa-solid fa-tag",
                CategoryColor = b.Category.Color ?? "#6c757d",
                Limit = b.AmountLimit,
                Spent = totalSpent,
                DistributionMode = b.DistributionMode,
                DistributionDays = b.DistributionDays,
                DailyAvailable = BudgetDistributionHelper.Distribute(b.AmountLimit - totalSpent,
                    b.DistributionMode, b.DistributionDays, request.Year, request.Month, now),
                ProjectedAmount = projected,
                ShowPacingAlert = showAlert,
                PacingDeviation = deviation
            });
        }

        // Only the full dashboard opts in. Calendar/planning callers receive actual budgets as before.
        if(request.IncludeInformationalCategories) {
            var budgetCategories=budgets.Select(b=>b.CategoryID).ToHashSet();
            foreach(var category in cashExpenses.Concat(cardExpenses).Where(t=>!budgetCategories.Contains(t.CategoryID))
                .GroupBy(t=>t.CategoryID).Where(g=>g.Sum(t=>t.Amount)>0).OrderByDescending(g=>g.Sum(t=>t.Amount))) {
                var display=category.First();
                model.Add(new BudgetStatusViewModel {IsInformational=true,CategoryId=category.Key,
                    CategoryName=display.CategoryName,CategoryIcon=display.CategoryIcon??"fa-solid fa-tag",
                    CategoryColor=display.CategoryColor??"#6c757d",Spent=category.Sum(t=>t.Amount)});
            }
        }
        return model;
    }
}
