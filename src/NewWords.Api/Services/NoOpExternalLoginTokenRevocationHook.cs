using NewWords.Api.Entities;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class NoOpExternalLoginTokenRevocationHook : IExternalLoginTokenRevocationHook
{
    public Task RevokeAsync(User user)
    {
        // Fallback implementation for hosts that do not register the Apple-aware hook. Google ID
        // tokens are short-lived and need no provider revocation.
        return Task.CompletedTask;
    }
}
