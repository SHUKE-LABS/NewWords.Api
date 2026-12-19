using NewWords.Api.Entities;

namespace NewWords.Api.Services.interfaces;

public interface IExternalLoginTokenRevocationHook
{
    Task RevokeAsync(User user);
}
