using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class WordAddRateLimiter(IConfiguration configuration, TimeProvider timeProvider)
        : HourlyRateLimiter(
            configuration,
            timeProvider,
            VocabularyConstants.AddGenerationRateLimitConfigKey,
            VocabularyConstants.DefaultAddGenerationRateLimitPerHour), IWordAddRateLimiter;
}
