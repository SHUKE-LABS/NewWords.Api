using Api.Framework;
using Microsoft.Extensions.Logging;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Auth;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

/// <summary>
/// Resolves Sign in with Apple identities. A user is found by Apple subject first; only a
/// verified, non-relay email links an existing verified user. Private-relay addresses can create
/// a new account but never link an existing account by email.
/// </summary>
public sealed class AppleAuthService(
    IAppleIdTokenVerifier appleIdTokenVerifier,
    IAppleSignInClient appleSignInClient,
    IUserRepository userRepository,
    IRepositoryBase<UserExternalLogin> userExternalLoginRepository,
    ILogger<AppleAuthService> logger)
    : ExternalLoginAuthService(userRepository, userExternalLoginRepository), IAppleAuthService
{
    public const string Provider = "apple";

    private const string ExistingEmailMessage =
        "This email is already used by another account. " +
        "If it is yours, sign in with your email and password, then verify your email in Settings " +
        "to use Apple sign-in.";

    private const string MissingEmailMessage = "The sign-in ID token did not provide an email address.";

    public async Task<bool> IsTokenLinkedToUserAsync(long userId, string idToken)
    {
        var payload = await appleIdTokenVerifier.VerifyAsync(idToken);
        return await IsSubjectLinkedToUserAsync(userId, Provider, payload.Subject);
    }

    public async Task<User> ResolveOrCreateUserAsync(
        string idToken,
        string? authorizationCode,
        string? nativeLanguage = null,
        string? learningLanguage = null)
    {
        var payload = await appleIdTokenVerifier.VerifyAsync(idToken);
        var refreshToken = await ExchangeAuthorizationCodeAsync(authorizationCode);

        var externalLogin = await FindExternalLoginAsync(Provider, payload.Subject);
        if (externalLogin != null)
        {
            if (refreshToken != null && refreshToken != externalLogin.RefreshToken)
            {
                await UserExternalLoginRepository.UpdateAsync(
                    _ => new UserExternalLogin { RefreshToken = refreshToken },
                    login => login.Id == externalLogin.Id);
                externalLogin.RefreshToken = refreshToken;
            }

            return await GetLinkedUserAsync(externalLogin);
        }

        var email = payload.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        var user = payload.EmailVerified && !payload.IsPrivateEmail && email.Length > 0
            ? await UserRepository.GetFirstOrDefaultAsync(
                candidate => candidate.Email == email && candidate.EmailVerified == 1)
            : null;

        if (user == null)
        {
            if (email.Length == 0)
            {
                throw new BusinessException(MissingEmailMessage);
            }

            if (await UserRepository.GetFirstOrDefaultAsync(candidate => candidate.Email == email) != null)
            {
                throw new BusinessException(ExistingEmailMessage);
            }

            try
            {
                var hasExplicitLanguagePair =
                    !string.IsNullOrWhiteSpace(nativeLanguage) &&
                    !string.IsNullOrWhiteSpace(learningLanguage);
                user = await CreateUserAsync(
                    email,
                    payload.EmailVerified,
                    GoogleLoginRequest.NormalizeLanguage(nativeLanguage),
                    GoogleLoginRequest.NormalizeLanguage(learningLanguage),
                    hasExplicitLanguagePair);
            }
            catch (Exception exception) when (
                exception.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(ExistingEmailMessage);
            }
        }

        await LinkAsync(user.Id, Provider, payload.Subject, refreshToken);
        return user;
    }

    private async Task<string?> ExchangeAuthorizationCodeAsync(string? authorizationCode)
    {
        if (string.IsNullOrWhiteSpace(authorizationCode))
        {
            return null;
        }

        try
        {
            return await appleSignInClient.ExchangeAuthorizationCodeAsync(authorizationCode);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Apple authorization code exchange failed; signing in without a refresh token");
            return null;
        }
    }
}
