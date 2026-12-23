using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NewWords.Api.Models.DTOs.Auth;

public class GoogleLoginRequest
{
    /// <summary>
    /// Fallback stored for each language when a first external sign-in omits that value.
    /// Completion is persisted separately, so an explicit equal pair remains distinguishable
    /// from these defaults.
    /// </summary>
    public const string DefaultLanguage = "en";

    [Required]
    [JsonPropertyName("idToken")]
    public string IdToken { get; set; } = string.Empty;

    /// <summary>
    /// Optional for older clients. The API uses <see cref="DefaultLanguage"/> when omitted.
    /// </summary>
    [StringLength(20)]
    [JsonPropertyName("nativeLanguage")]
    public string? NativeLanguage { get; set; }

    /// <summary>
    /// Optional for older clients. The API uses <see cref="DefaultLanguage"/> when omitted.
    /// </summary>
    [StringLength(20)]
    [JsonPropertyName("learningLanguage")]
    public string? LearningLanguage { get; set; }

    public static string NormalizeLanguage(string? language)
    {
        return string.IsNullOrWhiteSpace(language)
            ? DefaultLanguage
            : language.Trim();
    }
}
