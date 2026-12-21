namespace NewWords.Api.Models;

/// <summary>
/// Sign in with Apple settings. The client ID is the native app bundle ID. The team/key values
/// are only needed when exchanging authorization codes or revoking refresh tokens.
/// </summary>
public sealed class AppleSignInOptions
{
    public const string SectionName = "AppleSignIn";

    public string ClientId { get; set; } = string.Empty;

    public string TeamId { get; set; } = string.Empty;

    public string KeyId { get; set; } = string.Empty;

    /// <summary>Base64 of the Sign in with Apple .p8 PEM private key.</summary>
    public string PrivateKeyB64 { get; set; } = string.Empty;

    public bool CanCallTokenEndpoints =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(TeamId)
        && !string.IsNullOrWhiteSpace(KeyId)
        && !string.IsNullOrWhiteSpace(PrivateKeyB64);
}
