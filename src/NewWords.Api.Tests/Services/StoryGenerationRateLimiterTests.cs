using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class StoryGenerationRateLimiterTests
    {
        private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));

        private static IConfiguration BuildConfig(string? storyLimit, string? lookupLimit = null)
        {
            return new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [StoryConstants.GenerationRateLimitConfigKey] = storyLimit,
                    [VocabularyConstants.LookupRateLimitConfigKey] = lookupLimit
                })
                .Build();
        }

        [Theory]
        [InlineData("3", 3)]
        [InlineData("0", 10)]
        [InlineData("-5", 10)]
        [InlineData(null, 10)]
        public void TryAcquire_UsesConfiguredLimit_WithPositiveFallback(string? configured, int expectedLimit)
        {
            var limiter = new StoryGenerationRateLimiter(BuildConfig(configured), _clock);

            for (var i = 0; i < expectedLimit; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue($"request #{i + 1} is within the limit");
            }

            limiter.TryAcquire(1).Should().BeFalse();
        }

        [Fact]
        public void TryAcquire_IsolatesUsers_AndAllowsAgainAfterOneHour()
        {
            var limiter = new StoryGenerationRateLimiter(BuildConfig("1"), _clock);

            limiter.TryAcquire(1).Should().BeTrue();
            limiter.TryAcquire(1).Should().BeFalse();
            limiter.TryAcquire(2).Should().BeTrue();

            _clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
            limiter.TryAcquire(1).Should().BeFalse();

            _clock.Advance(TimeSpan.FromSeconds(1));
            limiter.TryAcquire(1).Should().BeTrue();
        }

        [Fact]
        public void TryAcquire_StoriesAndLookupsAreCountedSeparately()
        {
            var config = BuildConfig(storyLimit: "1", lookupLimit: "2");
            var stories = new StoryGenerationRateLimiter(config, _clock);
            var lookups = new WordLookupRateLimiter(config, _clock);

            stories.TryAcquire(1).Should().BeTrue();
            stories.TryAcquire(1).Should().BeFalse();

            lookups.TryAcquire(1).Should().BeTrue();
            lookups.TryAcquire(1).Should().BeTrue();
            lookups.TryAcquire(1).Should().BeFalse();
        }
    }
}
