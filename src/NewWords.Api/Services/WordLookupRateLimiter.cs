using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class WordLookupRateLimiter(IConfiguration configuration, TimeProvider timeProvider)
        : HourlyRateLimiter(
            configuration,
            timeProvider,
            VocabularyConstants.LookupRateLimitConfigKey,
            VocabularyConstants.DefaultLookupRateLimitPerHour), IWordLookupRateLimiter;
}
