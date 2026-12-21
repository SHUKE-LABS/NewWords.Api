using NewWords.Api.Entities;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class NoOpExternalLoginTokenRevocationHook : IExternalLoginTokenRevocationHook
{
    public Task RevokeAsync(User user)
    {
        // Google ID tokens are short-lived and need no provider revocation. A future provider can
        // replace this hook when it stores a revocable credential in UserExternalLogin.
        return Task.CompletedTask;
    }
}
