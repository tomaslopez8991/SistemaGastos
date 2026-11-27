using System.ComponentModel.DataAnnotations;
namespace SistemaGastos.Application.ViewModels;
public class LoginVM
{
    [Required, StringLength(50)] public string Username { get; set; } = "";
    [Required, StringLength(128), DataType(DataType.Password)] public string Password { get; set; } = "";
}
