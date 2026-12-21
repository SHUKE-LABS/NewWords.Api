using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NewWords.Api.Models;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class AppleSignInClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AppleSignInOptions> options,
    TimeProvider timeProvider) : IAppleSignInClient
{
    public const string ClientSecretAudience = "https://appleid.apple.com";
    public const string TokenEndpoint = "https://appleid.apple.com/auth/token";
    public const string RevokeEndpoint = "https://appleid.apple.com/auth/revoke";

    internal static readonly TimeSpan ClientSecretLifetime = TimeSpan.FromMinutes(5);

    private sealed class TokenResponse
    {
        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }
    }

    // Kept for callers/tests that construct the client with a custom HttpClient. Production uses
    // IHttpClientFactory so revocation does not capture a singleton HttpClient handler forever.
    public AppleSignInClient(
        HttpClient httpClient,
        IOptions<AppleSignInOptions> options,
        TimeProvider timeProvider)
        : this(new SingleHttpClientFactory(httpClient), options, timeProvider)
    {
    }

    public async Task<string?> ExchangeAuthorizationCodeAsync(string authorizationCode)
    {
        using var response = await PostAsync(TokenEndpoint, new Dictionary<string, string>
        {
            ["code"] = authorizationCode,
            ["grant_type"] = "authorization_code",
        });
        var body = await response.Content.ReadFromJsonAsync<TokenResponse>();
        return string.IsNullOrWhiteSpace(body?.RefreshToken) ? null : body.RefreshToken;
    }

    public async Task RevokeRefreshTokenAsync(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        using var response = await PostAsync(RevokeEndpoint, new Dictionary<string, string>
        {
            ["token"] = refreshToken,
            ["token_type_hint"] = "refresh_token",
        });
    }

    /// <summary>
    /// Builds the ES256 client secret Apple requires: header kid; iss = team ID, aud = Apple,
    /// sub = client ID, iat, and exp.
    /// </summary>
    internal string CreateClientSecret()
    {
        var apple = options.Value;
        if (!apple.CanCallTokenEndpoints)
        {
            throw new InvalidOperationException(
                "Sign in with Apple token endpoints are not configured. Set AppleSignIn:ClientId, " +
                "TeamId, KeyId, and PrivateKeyB64.");
        }

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(Encoding.UTF8.GetString(Convert.FromBase64String(apple.PrivateKeyB64)));
        var now = timeProvider.GetUtcNow();
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = apple.TeamId,
                Audience = ClientSecretAudience,
                IssuedAt = now.UtcDateTime,
                Expires = (now + ClientSecretLifetime).UtcDateTime,
                Claims = new Dictionary<string, object>
                {
                    [JwtRegisteredClaimNames.Sub] = apple.ClientId,
                },
                SigningCredentials = new SigningCredentials(
                    new ECDsaSecurityKey(ecdsa) { KeyId = apple.KeyId },
                    SecurityAlgorithms.EcdsaSha256)
                {
                    CryptoProviderFactory = new CryptoProviderFactory
                    {
                        CacheSignatureProviders = false,
                    },
                },
            });
    }

    private async Task<HttpResponseMessage> PostAsync(
        string endpoint,
        Dictionary<string, string> fields)
    {
        fields["client_id"] = options.Value.ClientId;
        fields["client_secret"] = CreateClientSecret();
        var httpClient = httpClientFactory.CreateClient();
        var response = await httpClient.PostAsync(endpoint, new FormUrlEncodedContent(fields));
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Apple request to {endpoint} failed with status {status}.");
        }

        return response;
    }

    private sealed class SingleHttpClientFactory(HttpClient httpClient) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => httpClient;
    }
}
