using MediatR;
namespace SistemaGastos.Application.Features.Auth.Commands;
public record ResetPasswordCommand(string Token, string NewPassword) : IRequest<bool>;
