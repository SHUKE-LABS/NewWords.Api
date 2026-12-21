using NewWords.Api.Entities;

namespace NewWords.Api.Services.interfaces;

public interface IGoogleAuthService
{
    Task<User> ResolveOrCreateUserAsync(
        string idToken,
        string? nativeLanguage = null,
        string? learningLanguage = null);

    Task<bool> IsTokenLinkedToUserAsync(long userId, string idToken);
}
