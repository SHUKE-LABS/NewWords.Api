using System.ComponentModel.DataAnnotations;

namespace NewWords.Api.Models.DTOs.Account;

public class RequestPasswordResetRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;
}
