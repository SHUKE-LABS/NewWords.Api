namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Enforces a per-user rate limit on added words that call the model, to bound LLM cost.
    /// </summary>
    public interface IWordAddRateLimiter
    {
        /// <summary>
        /// Attempts to consume one model-call slot for <paramref name="userId"/>.
        /// Returns false when the user has already reached the hourly limit.
        /// </summary>
        bool TryAcquire(int userId);
    }
}
