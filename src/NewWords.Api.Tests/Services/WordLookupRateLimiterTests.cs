using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class WordLookupRateLimiterTests
    {
        private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
        {
            private DateTimeOffset _now = start;

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan delta) => _now += delta;
        }

        private static IConfiguration BuildConfig(string? limit = null)
        {
            var data = new Dictionary<string, string?>();
            if (limit != null)
            {
                data[VocabularyConstants.LookupRateLimitConfigKey] = limit;
            }

            return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
        }

        [Fact]
        public void TryAcquire_Allows60PerHour_Blocks61st_AndIsolatesUsers()
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
            var limiter = new WordLookupRateLimiter(BuildConfig(), clock);

            for (var i = 0; i < 60; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue($"lookup #{i + 1} should be allowed");
            }

            limiter.TryAcquire(1).Should().BeFalse("61st lookup within an hour must be blocked");
            limiter.TryAcquire(2).Should().BeTrue("rate limit must be isolated per user");
        }

        [Fact]
        public void TryAcquire_SlidingWindow_ReleasesSlotsAfterOneHour_AndPrunesEmptyBuckets()
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
            var limiter = new WordLookupRateLimiter(BuildConfig(), clock);

            for (var i = 0; i < 30; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue();
            }

            clock.Advance(TimeSpan.FromMinutes(30));

            for (var i = 0; i < 30; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue();
            }

            limiter.TryAcquire(1).Should().BeFalse();

            // 61 minutes after start: the first 30 entries expired, the next 30 are still active.
            clock.Advance(TimeSpan.FromMinutes(31));

            for (var i = 0; i < 30; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue();
            }

            limiter.TryAcquire(1).Should().BeFalse();

            // Advance past the full window and touch another user to trigger pruning of user 1.
            clock.Advance(TimeSpan.FromHours(2));
            limiter.TryAcquire(2).Should().BeTrue();
            limiter.TrackedUserCount.Should().Be(1);
        }

        [Theory]
        [InlineData("3", 3)]
        [InlineData("0", VocabularyConstants.DefaultLookupRateLimitPerHour)]
        [InlineData("-5", VocabularyConstants.DefaultLookupRateLimitPerHour)]
        [InlineData(null, VocabularyConstants.DefaultLookupRateLimitPerHour)]
        public void TryAcquire_UsesConfiguredLimit_WithPositiveFallback(string? configured, int expectedLimit)
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
            var limiter = new WordLookupRateLimiter(BuildConfig(configured), clock);

            for (var i = 0; i < expectedLimit; i++)
            {
                limiter.TryAcquire(1).Should().BeTrue();
            }

            limiter.TryAcquire(1).Should().BeFalse();
        }
    }
}
