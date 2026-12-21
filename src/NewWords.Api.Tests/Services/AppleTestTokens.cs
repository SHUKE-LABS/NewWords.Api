using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NewWords.Api.Services;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// Signs Apple-shaped identity tokens with a generated RSA key and publishes that key as JWKS.
/// </summary>
internal sealed class AppleTestTokens : IDisposable
{
    public const string ClientId = "com.shukebeta.newwords";
    public const string KeyId = "test-apple-key";

    private readonly RSA rsa = RSA.Create(2048);

    public string JwksJson => ToJwks(rsa, KeyId);

    public static string ToJwks(RSA signingKey, string keyId)
    {
        var parameters = signingKey.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    kid = keyId,
                    use = "sig",
                    alg = "RS256",
                    n = Base64UrlEncoder.Encode(parameters.Modulus),
                    e = Base64UrlEncoder.Encode(parameters.Exponent),
                },
            },
        });
    }

    public string Create(
        string subject = "apple-subject",
        string? email = "someone@example.com",
        object? emailVerified = null,
        object? isPrivateEmail = null,
        string issuer = AppleIdTokenVerifier.Issuer,
        string audience = ClientId,
        DateTime? expires = null,
        RSA? signingKey = null,
        string keyId = KeyId)
    {
        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Sub] = subject,
        };
        if (email != null)
        {
            claims["email"] = email;
        }

        claims["email_verified"] = emailVerified ?? "true";
        if (isPrivateEmail != null)
        {
            claims["is_private_email"] = isPrivateEmail;
        }

        var expiresAt = expires ?? DateTime.UtcNow.AddMinutes(10);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = audience,
                IssuedAt = expiresAt.AddMinutes(-20),
                Expires = expiresAt,
                Claims = claims,
                SigningCredentials = new SigningCredentials(
                    new RsaSecurityKey(signingKey ?? rsa) { KeyId = keyId },
                    SecurityAlgorithms.RsaSha256),
            });
    }

    public void Dispose()
    {
        rsa.Dispose();
    }
}

internal sealed class RecordingHttpHandler(
    Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content == null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method, request.RequestUri!, body));
        return respond(request);
    }

    public static HttpResponseMessage Json(
        string json,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(json),
        };
    }
}
