using System.Text.Json.Serialization;

namespace NewWords.Api.Models.DTOs.Account;

/// <summary>
/// Optional confirmation credentials for account deletion. Password accounts may continue to
/// send an empty body; passwordless external-login accounts must send a freshly issued linked
/// Google or Apple ID token in <see cref="IdToken"/>.
/// </summary>
public class DeleteAccountRequest
{
    [JsonPropertyName("idToken")]
    public string? IdToken { get; set; }
}
