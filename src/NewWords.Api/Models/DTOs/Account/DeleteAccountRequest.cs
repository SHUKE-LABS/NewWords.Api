using System.Text.Json.Serialization;

namespace NewWords.Api.Models.DTOs.Account;

/// <summary>
/// Optional confirmation credentials for account deletion. Password accounts must provide their
/// password; passwordless external-login accounts may send an empty body.
/// </summary>
public class DeleteAccountRequest
{
    [JsonPropertyName("password")]
    public string? Password { get; set; }
}
