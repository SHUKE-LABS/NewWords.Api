using Google.Apis.Auth;

namespace NewWords.Api.Services.interfaces;

public interface IGoogleIdTokenVerifier
{
    Task<GoogleJsonWebSignature.Payload> VerifyAsync(string idToken);
}
