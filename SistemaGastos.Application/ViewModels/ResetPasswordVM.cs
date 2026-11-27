using System.ComponentModel.DataAnnotations;
namespace SistemaGastos.Application.ViewModels;
public class ResetPasswordVM
{
    [Required, StringLength(128)] public string Token { get; set; } = "";
    [Required, StringLength(128, MinimumLength = 12), DataType(DataType.Password)] public string NewPassword { get; set; } = "";
    [Required, Compare(nameof(NewPassword)), DataType(DataType.Password)] public string ConfirmPassword { get; set; } = "";
}
