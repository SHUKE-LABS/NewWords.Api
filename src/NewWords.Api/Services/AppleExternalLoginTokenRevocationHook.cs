using Api.Framework;
using Microsoft.Extensions.Logging;
using NewWords.Api.Entities;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

/// <summary>
/// Revokes refresh tokens stored for Apple external logins before local account deletion.
/// Apple failures are deliberately non-fatal because local account deletion must still complete.
/// </summary>
public sealed class AppleExternalLoginTokenRevocationHook(
    IRepositoryBase<UserExternalLogin> userExternalLoginRepository,
    IAppleSignInClient appleSignInClient,
    ILogger<AppleExternalLoginTokenRevocationHook> logger) : IExternalLoginTokenRevocationHook
{
    public async Task RevokeAsync(User user)
    {
        try
        {
            var logins = await userExternalLoginRepository.GetListAsync(
                login => login.UserId == user.Id && login.Provider == AppleAuthService.Provider);
            foreach (var login in logins)
            {
                if (string.IsNullOrWhiteSpace(login.RefreshToken))
                {
                    continue;
                }

                try
                {
                    await appleSignInClient.RevokeRefreshTokenAsync(login.RefreshToken);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(
                        exception,
                        "Apple token revocation failed for user {UserId}; continuing account deletion",
                        user.Id);
                }
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Apple token lookup failed for user {UserId}; continuing account deletion",
                user.Id);
        }
    }
}
