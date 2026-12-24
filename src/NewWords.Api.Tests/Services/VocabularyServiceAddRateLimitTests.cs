using FluentAssertions;
using LLM.Models;
using Microsoft.Extensions.Configuration;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// The hourly limit on model calls made by adding words, on real repositories and limiters.
/// </summary>
public sealed class VocabularyServiceAddRateLimitTests : IDisposable
{
    private readonly ReviewTestDatabase _database = new();

    public VocabularyServiceAddRateLimitTests()
    {
        _database.LanguageService
            .Setup(l => l.GetMarkdownExplanationWithFallbackAsync(It.IsAny<string>(), "Chinese", "English"))
            .ReturnsAsync((string word, string _, string _) => new ExplanationResult
            {
                IsSuccess = true, Markdown = $"**{word}**\nA word.", ModelName = "fake:model"
            });
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Add_OverTheLimit_FailsWithoutModelCallOrRows_AndSucceedsAfterTheWindow()
    {
        var service = _database.CreateVocabularyService(CreateAddLimiter(2));
        await Add(service, "one");
        await Add(service, "two");
        var rowsBefore = CountRows();

        await ShouldBeLimited(service, "three");

        VerifyModelCalls("three", Times.Never());
        CountRows().Should().Be(rowsBefore);

        _database.Clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        await ShouldBeLimited(service, "three");

        _database.Clock.Advance(TimeSpan.FromSeconds(1));
        (await Add(service, "three")).WordText.Should().Be("three");
        VerifyModelCalls("three", Times.Once());
    }

    [Fact]
    public async Task Add_WordWithAnExplanation_UsesNoSlot_AndSucceedsWhenTheLimitIsUsedUp()
    {
        _database.AddWord("apple");
        _database.AddWord("pear");
        var service = _database.CreateVocabularyService(CreateAddLimiter(1));

        await Add(service, "apple");
        await Add(service, "one");
        await ShouldBeLimited(service, "two");

        var pear = await Add(service, "pear");
        _database.UserWord(1, pear.Id).Should().NotBeNull();
        VerifyModelCalls("apple", Times.Never());
        VerifyModelCalls("pear", Times.Never());
    }

    [Fact]
    public async Task Add_AtTheFreeWordCap_ReportsTheCap_AndUsesNoSlot()
    {
        var limiter = CreateAddLimiter(1);
        var atCap = _database.CreateVocabularyService(limiter, freeWordCap: 0);

        var act = () => Add(atCap, "one");

        (await act.Should().ThrowAsync<BusinessException>())
            .Which.ErrorCode.Should().Be(EntitlementConstants.FreeWordCapReachedErrorCode);
        var belowCap = _database.CreateVocabularyService(limiter);
        await Add(belowCap, "one");
        await ShouldBeLimited(belowCap, "two");
    }

    [Fact]
    public async Task Add_FailedModelCall_UsesASlot()
    {
        _database.LanguageService
            .Setup(l => l.GetMarkdownExplanationWithFallbackAsync("broken", "Chinese", "English"))
            .ReturnsAsync(new ExplanationResult { IsSuccess = false, ErrorMessage = "down" });
        var service = _database.CreateVocabularyService(CreateAddLimiter(1));

        var act = () => Add(service, "broken");

        (await act.Should().ThrowAsync<BusinessException>())
            .Which.ErrorCode.Should().NotBe(VocabularyConstants.AddGenerationRateLimitExceededErrorCode);
        VerifyModelCalls("broken", Times.Once());
        await ShouldBeLimited(service, "one");
    }

    [Fact]
    public async Task Add_IsCountedPerUser_AndSeparatelyFromLookupsAndStories()
    {
        var configuration = BuildConfiguration(1);
        var stories = new StoryGenerationRateLimiter(configuration, _database.Clock);
        var service = _database.CreateVocabularyService(
            new WordAddRateLimiter(configuration, _database.Clock),
            new WordLookupRateLimiter(configuration, _database.Clock));

        await service.LookupWordAsync(1, "looked", "en", "zh");
        stories.TryAcquire(1).Should().BeTrue();
        await Add(service, "one");
        await ShouldBeLimited(service, "two");
        await Add(service, "two", userId: 2);

        // User 2 used up adding, which leaves lookups and stories available.
        await ShouldBeLimited(service, "three", userId: 2);
        await service.LookupWordAsync(2, "three", "en", "zh");
        stories.TryAcquire(2).Should().BeTrue();
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("0", 60)]
    [InlineData("-5", 60)]
    [InlineData(null, 60)]
    public void TryAcquire_UsesConfiguredLimit_WithPositiveFallback(string? configured, int expectedLimit)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vocabulary:AddGenerationRateLimitPerHour"] = configured
            })
            .Build();
        var limiter = new WordAddRateLimiter(configuration, _database.Clock);

        for (var i = 0; i < expectedLimit; i++)
        {
            limiter.TryAcquire(1).Should().BeTrue($"call #{i + 1} is within the limit");
        }

        limiter.TryAcquire(1).Should().BeFalse();
    }

    private WordAddRateLimiter CreateAddLimiter(int limit) => new(BuildConfiguration(limit), _database.Clock);

    /// <summary>Gives all three limiters the same limit.</summary>
    private static IConfiguration BuildConfiguration(int limit) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [VocabularyConstants.AddGenerationRateLimitConfigKey] = limit.ToString(),
            [VocabularyConstants.LookupRateLimitConfigKey] = limit.ToString(),
            [StoryConstants.GenerationRateLimitConfigKey] = limit.ToString()
        })
        .Build();

    private static Task<WordExplanation> Add(VocabularyService service, string word, int userId = 1) =>
        service.AddUserWordAsync(userId, word, "en", "zh");

    private static async Task ShouldBeLimited(VocabularyService service, string word, int userId = 1)
    {
        var act = () => Add(service, word, userId);
        var exception = (await act.Should().ThrowAsync<BusinessException>()).Which;
        exception.ErrorCode.Should().Be(42905);
        exception.Message.Should().Be("Too many new words added. Please try again later.");
    }

    private (int Words, int Explanations, int UserWords, int Forms) CountRows() => (
        _database.Db.Queryable<WordCollection>().Count(),
        _database.Db.Queryable<WordExplanation>().Count(),
        _database.Db.Queryable<UserWord>().Count(),
        _database.Db.Queryable<WordLookupForm>().Count());

    private void VerifyModelCalls(string word, Times times) => _database.LanguageService.Verify(
        l => l.GetMarkdownExplanationWithFallbackAsync(word, It.IsAny<string>(), It.IsAny<string>()), times);
}
