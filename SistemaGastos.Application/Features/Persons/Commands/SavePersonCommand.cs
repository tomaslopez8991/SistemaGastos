using MediatR;

namespace SistemaGastos.Application.Features.Persons.Commands;

public record SavePersonCommand(int UserID, int ID, string Name, int? CollectionDay, decimal? DiscountAmount, string? CollectionFrom, int? DiscountInstallments = null, string? DiscountStartYearMonth = null, string? DiscountDescription = null, bool UpdateDiscountPlan = false, bool UpdateCollectionSettings = true) : IRequest<int>;
