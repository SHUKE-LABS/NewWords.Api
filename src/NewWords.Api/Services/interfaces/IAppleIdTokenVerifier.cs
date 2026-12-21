namespace NewWords.Api.Services.interfaces;

public sealed record AppleIdTokenPayload(
    string Subject,
    string? Email,
    bool EmailVerified,
    bool IsPrivateEmail);

public interface IAppleIdTokenVerifier
{
    Task<AppleIdTokenPayload> VerifyAsync(string idToken);
}
