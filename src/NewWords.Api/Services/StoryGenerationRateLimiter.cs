using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class StoryGenerationRateLimiter(IConfiguration configuration, TimeProvider timeProvider)
        : HourlyRateLimiter(
            configuration,
            timeProvider,
            StoryConstants.GenerationRateLimitConfigKey,
            StoryConstants.DefaultGenerationRateLimitPerHour), IStoryGenerationRateLimiter;
}
