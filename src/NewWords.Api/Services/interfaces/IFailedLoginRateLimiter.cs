namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Enforces a per-account limit on failed password logins to stop password guessing.
    /// </summary>
    public interface IFailedLoginRateLimiter
    {
        /// <summary>
        /// Attempts to consume one login attempt for <paramref name="userId"/>.
        /// Returns false when the account has already reached the hourly limit.
        /// </summary>
        bool TryAcquire(int userId);

        /// <summary>
        /// Forgets the attempts counted for <paramref name="userId"/>, after a successful login.
        /// </summary>
        void Clear(int userId);
    }
}
