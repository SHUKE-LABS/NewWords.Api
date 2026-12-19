using NewWords.Api.Entities;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class NoOpExternalLoginTokenRevocationHook : IExternalLoginTokenRevocationHook
{
    public Task RevokeAsync(User user)
    {
        // External-login storage and provider credentials are added by the Apple integration ticket.
        return Task.CompletedTask;
    }
}
