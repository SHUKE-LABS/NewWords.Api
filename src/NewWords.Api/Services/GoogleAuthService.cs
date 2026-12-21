using Api.Framework;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Auth;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class GoogleAuthService(
    IGoogleIdTokenVerifier googleIdTokenVerifier,
    IUserRepository userRepository,
    IRepositoryBase<UserExternalLogin> userExternalLoginRepository)
    : ExternalLoginAuthService(userRepository, userExternalLoginRepository), IGoogleAuthService
{
    public const string Provider = "google";

    private const string ExistingUnverifiedEmailMessage =
        "This email is already used by an account whose email is not verified. " +
        "If it is yours, sign in with your email and password, then verify your email in Settings " +
        "to use Google sign-in.";

    private const string MissingEmailMessage = "The sign-in ID token did not provide an email address.";

    public async Task<bool> IsTokenLinkedToUserAsync(long userId, string idToken)
    {
        var payload = await googleIdTokenVerifier.VerifyAsync(idToken);
        return await IsSubjectLinkedToUserAsync(userId, Provider, payload.Subject);
    }

    public async Task<User> ResolveOrCreateUserAsync(
        string idToken,
        string? nativeLanguage = null,
        string? learningLanguage = null)
    {
        var payload = await googleIdTokenVerifier.VerifyAsync(idToken);
        if (string.IsNullOrWhiteSpace(payload.Subject))
        {
            throw new BusinessException("Invalid or expired sign-in ID token");
        }

        var externalLogin = await FindExternalLoginAsync(Provider, payload.Subject);
        if (externalLogin != null)
        {
            return await GetLinkedUserAsync(externalLogin);
        }

        var email = payload.Email?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new BusinessException(MissingEmailMessage);
        }

        var user = payload.EmailVerified
            ? await UserRepository.GetFirstOrDefaultAsync(
                candidate => candidate.Email == email && candidate.EmailVerified == 1)
            : null;

        if (user == null)
        {
            var existingUser = await UserRepository.GetFirstOrDefaultAsync(
                candidate => candidate.Email == email);
            if (existingUser != null)
            {
                throw new BusinessException(ExistingUnverifiedEmailMessage);
            }

            try
            {
                user = await CreateUserAsync(
                    email,
                    payload.EmailVerified,
                    NormalizeLanguage(nativeLanguage),
                    NormalizeLanguage(learningLanguage));
            }
            catch (Exception exception) when (
                exception.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessException(ExistingUnverifiedEmailMessage);
            }
        }

        await LinkAsync(user.Id, Provider, payload.Subject);
        return user;
    }

    private static string NormalizeLanguage(string? language)
    {
        return string.IsNullOrWhiteSpace(language)
            ? GoogleLoginRequest.DefaultLanguage
            : language.Trim();
    }
}
