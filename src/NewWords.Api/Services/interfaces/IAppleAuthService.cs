using NewWords.Api.Entities;

namespace NewWords.Api.Services.interfaces;

public interface IAppleAuthService
{
    Task<User> ResolveOrCreateUserAsync(string idToken, string? authorizationCode);
    Task<bool> IsTokenLinkedToUserAsync(long userId, string idToken);
}
