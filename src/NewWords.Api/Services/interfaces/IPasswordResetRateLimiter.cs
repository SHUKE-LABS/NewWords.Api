namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Enforces a per-account limit on password-reset mails.
    /// </summary>
    public interface IPasswordResetRateLimiter
    {
        /// <summary>
        /// Attempts to consume one mail for <paramref name="userId"/>.
        /// Returns false when the account has already reached the hourly limit.
        /// </summary>
        bool TryAcquire(int userId);
    }
}
