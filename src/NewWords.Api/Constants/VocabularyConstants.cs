namespace NewWords.Api.Constants
{
    /// <summary>
    /// Constants for vocabulary lookup (issue #63), adding words (issue #128) and explanation refresh
    /// (issue #122).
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

        /// <summary>
        /// Business error code returned when adding a word needs a model call and the user has used
        /// up the hourly limit for those.
        /// </summary>
        public const int AddGenerationRateLimitExceededErrorCode = 42905;

        /// <summary>
        /// Default maximum number of added words per user that may call the model within a rolling
        /// 1-hour window. Words that already have an explanation are not counted.
        /// </summary>
        public const int DefaultAddGenerationRateLimitPerHour = 60;

        /// <summary>
        /// Configuration key (Redis/ConfigManager or appsettings) for the per-user hourly limit on
        /// added words that call the model. Tunable without redeploy.
        /// </summary>
        public const string AddGenerationRateLimitConfigKey = "Vocabulary:AddGenerationRateLimitPerHour";

        /// <summary>
        /// Business error code returned when a word already has an explanation from every configured
        /// model, so a refresh has nothing left to try. The app depends on this value.
        /// </summary>
        public const int ExplanationModelsExhaustedErrorCode = 40901;
    }
}
