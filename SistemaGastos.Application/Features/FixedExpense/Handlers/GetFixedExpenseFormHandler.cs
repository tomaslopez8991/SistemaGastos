using AutoMapper;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SistemaGastos.Application.DTOs;
using SistemaGastos.Application.Features.FixedExpense.Queries;
using SistemaGastos.Application.Interfaces;

namespace SistemaGastos.Application.Features.FixedExpense.Handlers;

public class GetFixedExpenseFormHandler(IApplicationDbContext context, IMapper mapper)
    : IRequestHandler<GetFixedExpenseFormQuery, FixedExpenseFormDto>
{
    public async Task<FixedExpenseFormDto> Handle(GetFixedExpenseFormQuery request, CancellationToken cancellationToken)
    {
        var formDto = new FixedExpenseFormDto
        {
            Accounts = await context.Account
                .AsNoTracking()
                .Where(a => a.UserID == request.UserID)
                .Select(a => new AccountDropdownDto
                {
                    ID = a.ID,
                    Name = a.Name,
                    Type = a.Type.ToString()
                })
                .ToListAsync(cancellationToken),

            Categories = await context.Category
                .AsNoTracking()
                .Select(c => new CategoryDropdownDto
                {
                    ID = c.ID,
                    Name = c.Name
                })
                .ToListAsync(cancellationToken),

            Persons = await context.Person
                .AsNoTracking()
                .Where(p => p.UserID == request.UserID && p.Active)
                .OrderBy(p => p.Name)
                .Select(p => new PersonDropdownDto { ID = p.ID, Name = p.Name })
                .ToListAsync(cancellationToken)
        };

        if (request.ID.HasValue && request.ID.Value > 0)
        {
            // Edición: cargar gasto existente
            var expense = await context.FixedExpense
                .AsNoTracking()
                .Include(x => x.Loan)
                .Include(x => x.Account)
                .Include(x => x.Category)
                .FirstOrDefaultAsync(x => x.ID == request.ID.Value && x.UserID == request.UserID, cancellationToken);

            if (expense != null)
            {
                var loanPaymentDay = expense.PaymentDay;
                var firstPendingDate = expense.Loan == null ? expense.StartDate : SistemaGastos.Application.Helpers.LoanProjectionHelper.FirstPendingDate(expense);
                if (request.Year.HasValue && request.Month.HasValue)
                {
                    var rows = await context.ProjectionScheduleOverride.AsNoTracking()
                        .Where(o => o.UserID == request.UserID && o.YearMonth == $"{request.Year:D4}-{request.Month:D2}")
                        .ToListAsync(cancellationToken);
                    expense.Amount = SistemaGastos.Application.Helpers.MonthlyProjectionHelper.Amount(rows, "GastoFijo", expense.ID, expense.Amount);
                    expense.PaymentDay = SistemaGastos.Application.Helpers.MonthlyProjectionHelper.Day(rows,
                        expense.CreditCardAccountID.HasValue ? "TarjetaCredito" : "GastoFijo",
                        expense.CreditCardAccountID ?? expense.ID, expense.PaymentDay, request.Year.Value, request.Month.Value);
                }
                formDto.Expense = mapper.Map<FixedExpenseDto>(expense);
                if (expense.Loan != null)
                {
                    formDto.Expense.StartDate = firstPendingDate;
                    formDto.Expense.Loan = SistemaGastos.Application.Helpers.LoanProjectionHelper.Summary(expense.Loan);
                    formDto.Expense.LoanTerms = new LoanTermsDto {
                        OriginalPrincipal = expense.Loan.OriginalPrincipal, PaymentDay = loanPaymentDay,
                        TotalInstallments = expense.Loan.TotalInstallments, RemainingInstallments = expense.Loan.RemainingInstallments,
                        PayoffAmount = expense.Loan.PayoffAmount, PayoffQuoteDate = expense.Loan.PayoffQuoteDate };
                }
            }
        }
        else
        {
            // Nuevo gasto: inicializar DTO vacío
            formDto.Expense = new FixedExpenseDto
            {
                ID = 0,
                Active = true,
                PaymentDay = 1
            };
        }

        return formDto;
    }
}
