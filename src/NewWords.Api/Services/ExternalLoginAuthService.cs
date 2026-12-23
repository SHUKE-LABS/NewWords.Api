using Api.Framework;
using Api.Framework.Helper;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;

namespace NewWords.Api.Services;

/// <summary>
/// Shared subject lookup, linking, and passwordless-user creation for external providers.
/// </summary>
public abstract class ExternalLoginAuthService(
    IUserRepository userRepository,
    IRepositoryBase<UserExternalLogin> userExternalLoginRepository)
{
    protected IUserRepository UserRepository { get; } = userRepository;
    protected IRepositoryBase<UserExternalLogin> UserExternalLoginRepository { get; } = userExternalLoginRepository;

    protected Task<UserExternalLogin?> FindExternalLoginAsync(string provider, string subject)
    {
        return UserExternalLoginRepository.GetFirstOrDefaultAsync(
            login => login.Provider == provider && login.ProviderSubject == subject);
    }

    protected async Task<bool> IsSubjectLinkedToUserAsync(long userId, string provider, string subject)
    {
        var externalLogin = await UserExternalLoginRepository.GetFirstOrDefaultAsync(
            login => login.UserId == userId &&
                     login.Provider == provider &&
                     login.ProviderSubject == subject);
        return externalLogin != null;
    }

    protected async Task<User> GetLinkedUserAsync(UserExternalLogin externalLogin)
    {
        var user = await UserRepository.GetByIdAsync(externalLogin.UserId);
        if (user == null)
        {
            throw new InvalidOperationException(
                $"UserExternalLogin {externalLogin.Id} references missing User {externalLogin.UserId}");
        }

        return user;
    }

    protected Task LinkAsync(
        long userId,
        string provider,
        string subject,
        string? refreshToken = null)
    {
        return UserExternalLoginRepository.InsertAsync(new UserExternalLogin
        {
            UserId = checked((int)userId),
            Provider = provider,
            ProviderSubject = subject,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            RefreshToken = refreshToken,
        });
    }

    protected async Task<User> CreateUserAsync(
        string email,
        bool emailVerified,
        string nativeLanguage,
        string learningLanguage,
        bool languageSetupCompleted)
    {
        var user = new User
        {
            Email = email,
            EmailVerified = emailVerified ? 1 : 0,
            Gravatar = GravatarHelper.GetGravatarUrl(email),
            Salt = string.Empty,
            PasswordHash = string.Empty,
            NativeLanguage = nativeLanguage,
            CurrentLearningLanguage = learningLanguage,
            LanguageSetupCompleted = languageSetupCompleted,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };

        user.Id = checked((int)await UserRepository.InsertReturnIdentityAsync(user));
        return user;
    }
}
