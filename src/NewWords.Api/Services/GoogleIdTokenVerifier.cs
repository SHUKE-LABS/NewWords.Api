using Google.Apis.Auth;
using Microsoft.Extensions.Options;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Services.interfaces;
using Newtonsoft.Json;

namespace NewWords.Api.Services;

public sealed class GoogleIdTokenVerifier(IOptions<GoogleOAuthConfig> googleOAuthConfig)
    : IGoogleIdTokenVerifier
{
    private const string InvalidTokenMessage = "Invalid or expired sign-in ID token";
    private readonly GoogleOAuthConfig _googleOAuthConfig = googleOAuthConfig.Value;

    public async Task<GoogleJsonWebSignature.Payload> VerifyAsync(string idToken)
    {
        if (string.IsNullOrWhiteSpace(idToken))
        {
            throw new BusinessException(InvalidTokenMessage);
        }

        try
        {
            return await GoogleJsonWebSignature.ValidateAsync(
                idToken,
                new GoogleJsonWebSignature.ValidationSettings
                {
                    Audience = [_googleOAuthConfig.ClientId],
                });
        }
        catch (Exception exception) when (
            exception is InvalidJwtException or ArgumentException or FormatException or JsonException)
        {
            // Without the inner exception: a JSON error message can quote a part of the token.
            throw new BusinessException(InvalidTokenMessage);
        }
    }
}
