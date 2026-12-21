namespace NewWords.Api.Services.interfaces;

/// <summary>
/// Calls Apple's token and revoke endpoints with a short-lived client-secret JWT.
/// </summary>
public interface IAppleSignInClient
{
    /// <returns>The refresh token Apple issued, or null when the response carries none.</returns>
    Task<string?> ExchangeAuthorizationCodeAsync(string authorizationCode);

    Task RevokeRefreshTokenAsync(string refreshToken);
}
