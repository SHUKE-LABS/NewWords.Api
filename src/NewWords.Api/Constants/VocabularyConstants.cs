namespace NewWords.Api.Constants
{
    /// <summary>
    /// Constants for vocabulary tap-to-explain lookup (issue #63).
    /// </summary>
    public static class VocabularyConstants
    {
        /// <summary>
        /// Distinct business error code returned when a user exceeds the per-user word lookup rate
        /// limit. Follows the 4290x series alongside <see cref="EntitlementConstants"/>.
        /// </summary>
        public const int LookupRateLimitExceededErrorCode = 42903;

        /// <summary>
        /// Default maximum number of word lookups allowed per user within a rolling 1-hour window.
        /// </summary>
        public const int DefaultLookupRateLimitPerHour = 60;

        /// <summary>
        /// Configuration key (Redis/ConfigManager or appsettings) for the per-user hourly word
        /// lookup rate limit. Tunable without redeploy.
        /// </summary>
        public const string LookupRateLimitConfigKey = "Vocabulary:LookupRateLimitPerHour";
    }
}
