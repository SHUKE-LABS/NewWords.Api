namespace NewWords.Api.Models;

/// <summary>
/// Server-side Resend settings and the links sent by email. The API key is supplied by deployment
/// configuration and must never be committed to the repository.
/// </summary>
public class EmailVerificationOptions
{
    public const string SectionName = "EmailVerification";

    public string ApiKey { get; set; } = string.Empty;

    public string FromAddress { get; set; } = string.Empty;

    public string FromName { get; set; } = "NewWords";

    /// <summary>
    /// Absolute URL ending in the public verification action, for example
    /// <c>https://new-words-api.example.com/Account/VerifyEmail</c>.
    /// </summary>
    public string VerificationUrl { get; set; } = string.Empty;

    /// <summary>
    /// Absolute URL ending in the public password-reset page, for example
    /// <c>https://new-words-api.example.com/Account/ResetPassword</c>.
    /// </summary>
    public string PasswordResetUrl { get; set; } = string.Empty;
}
