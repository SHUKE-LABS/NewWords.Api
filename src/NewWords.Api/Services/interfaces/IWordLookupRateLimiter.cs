namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Enforces a per-user rate limit on word lookups to bound LLM cost.
    /// </summary>
    public interface IWordLookupRateLimiter
    {
        /// <summary>
        /// Attempts to consume one lookup slot for <paramref name="userId"/>.
        /// Returns false when the user has already reached the hourly limit.
        /// </summary>
        bool TryAcquire(int userId);
    }
}
