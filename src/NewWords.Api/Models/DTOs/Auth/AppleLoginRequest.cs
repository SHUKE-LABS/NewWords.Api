using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NewWords.Api.Models.DTOs.Auth;

/// <summary>
/// Sign in with Apple credentials supplied by the native client. The authorization code is
/// optional because Apple normally supplies it only during the first authorization.
/// </summary>
public sealed class AppleLoginRequest
{
    [Required]
    [JsonPropertyName("idToken")]
    public string IdToken { get; set; } = string.Empty;

    [JsonPropertyName("authorizationCode")]
    public string? AuthorizationCode { get; set; }

    /// <summary>
    /// Optional for older clients. The API uses the default language when omitted.
    /// </summary>
    [StringLength(20)]
    [JsonPropertyName("nativeLanguage")]
    public string? NativeLanguage { get; set; }

    /// <summary>
    /// Optional for older clients. The API uses the default language when omitted.
    /// </summary>
    [StringLength(20)]
    [JsonPropertyName("learningLanguage")]
    public string? LearningLanguage { get; set; }
}
