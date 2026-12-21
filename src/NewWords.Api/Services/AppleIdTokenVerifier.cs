using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

/// <summary>
/// Verifies Apple identity tokens against Apple's published JWKS: RS256 signature, Apple issuer,
/// the configured client ID as audience, and expiry.
/// </summary>
public sealed class AppleIdTokenVerifier(
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    IOptions<AppleSignInOptions> options,
    TimeProvider timeProvider) : IAppleIdTokenVerifier
{
    public const string Issuer = "https://appleid.apple.com";
    public const string KeysEndpoint = "https://appleid.apple.com/auth/keys";

    private const string InvalidTokenMessage = "Invalid or expired sign-in ID token";
    private const string KeysCacheKey = "AppleSignIn:Jwks";
    private const string PrivateRelayDomain = "@privaterelay.appleid.com";
    private static readonly TimeSpan KeysLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan MinimumRefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonWebTokenHandler TokenHandler = new();

    private sealed record CachedKeys(JsonWebKeySet Keys, DateTimeOffset FetchedAt);

    // Kept for callers/tests that construct the verifier with a custom HttpClient. Production uses
    // IHttpClientFactory so the singleton verifier does not capture a rotating handler.
    public AppleIdTokenVerifier(
        HttpClient httpClient,
        IMemoryCache memoryCache,
        IOptions<AppleSignInOptions> options,
        TimeProvider timeProvider)
        : this(new SingleHttpClientFactory(httpClient), memoryCache, options, timeProvider)
    {
    }

    /// <summary>
    /// Reads only the unverified issuer to route an account-deletion confirmation token. The
    /// selected verifier still validates the issuer, signature, audience, and lifetime.
    /// </summary>
    public static bool IsAppleIssued(string? idToken)
    {
        return TryRead(idToken)?.Issuer == Issuer;
    }

    public async Task<AppleIdTokenPayload> VerifyAsync(string idToken)
    {
        var clientId = options.Value.ClientId;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException(
                "Sign in with Apple is not configured. Set AppleSignIn:ClientId.");
        }

        var unverified = TryRead(idToken) ?? throw InvalidToken();
        var keys = await GetKeysAsync(unverified.Kid);

        TokenValidationResult result;
        try
        {
            result = await TokenHandler.ValidateTokenAsync(idToken, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = Issuer,
                ValidateAudience = true,
                ValidAudience = clientId,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = keys.GetSigningKeys(),
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                RequireExpirationTime = true,
                RequireSignedTokens = true,
            });
        }
        catch (SecurityTokenException)
        {
            throw InvalidToken();
        }
        catch (ArgumentException)
        {
            throw InvalidToken();
        }

        if (!result.IsValid || result.SecurityToken is not JsonWebToken token ||
            string.IsNullOrWhiteSpace(token.Subject))
        {
            throw InvalidToken();
        }

        var email = GetClaim(token, "email");
        return new AppleIdTokenPayload(
            token.Subject,
            email,
            IsTrue(GetClaim(token, "email_verified")),
            IsTrue(GetClaim(token, "is_private_email")) ||
            (email?.EndsWith(PrivateRelayDomain, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    private async Task<JsonWebKeySet> GetKeysAsync(string? kid)
    {
        var now = timeProvider.GetUtcNow();
        if (memoryCache.TryGetValue(KeysCacheKey, out CachedKeys? cached) && cached != null &&
            (cached.Keys.Keys.Any(key => key.Kid == kid) ||
             now - cached.FetchedAt < MinimumRefreshInterval))
        {
            return cached.Keys;
        }

        var httpClient = httpClientFactory.CreateClient();
        var keys = new JsonWebKeySet(await httpClient.GetStringAsync(KeysEndpoint));
        memoryCache.Set(KeysCacheKey, new CachedKeys(keys, now), KeysLifetime);
        return keys;
    }

    private static JsonWebToken? TryRead(string? idToken)
    {
        if (string.IsNullOrWhiteSpace(idToken) || !TokenHandler.CanReadToken(idToken))
        {
            return null;
        }

        try
        {
            return new JsonWebToken(idToken);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? GetClaim(JsonWebToken token, string type)
    {
        return token.TryGetClaim(type, out var claim) ? claim.Value : null;
    }

    private static bool IsTrue(string? value)
    {
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static BusinessException InvalidToken()
    {
        return new BusinessException(InvalidTokenMessage);
    }

    private sealed class SingleHttpClientFactory(HttpClient httpClient) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => httpClient;
    }
}
