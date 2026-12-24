namespace NewWords.Api.Services.interfaces;

public interface IPasswordResetService
{
    /// <summary>
    /// Sends a reset link, or the sign-in method when the account has no password. The caller cannot
    /// tell whether a mail was sent; a failed mail is only logged.
    /// </summary>
    Task RequestAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>Throws a business exception when <paramref name="token"/> cannot reset a password.</summary>
    Task EnsureValidTokenAsync(string token);

    /// <summary>Sets the new password and uses up <paramref name="token"/>.</summary>
    Task ResetAsync(string token, string password);
}
