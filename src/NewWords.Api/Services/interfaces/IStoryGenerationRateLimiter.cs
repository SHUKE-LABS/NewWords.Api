namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Enforces a per-user rate limit on manual story generation to bound LLM cost.
    /// </summary>
    public interface IStoryGenerationRateLimiter
    {
        /// <summary>
        /// Attempts to consume one story request slot for <paramref name="userId"/>.
        /// Returns false when the user has already reached the hourly limit.
        /// </summary>
        bool TryAcquire(int userId);
    }
}
