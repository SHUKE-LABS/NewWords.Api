using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Api.Framework;
using Api.Framework.Models;
using FluentAssertions;
using LLM;
using LLM.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Controllers;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Stories;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class StoryServiceTests
{
    private const int CurrentUserId = 7;
    private const string ProviderFailureMessage = "Could not generate a story right now. Please try again.";

    [Fact]
    public async Task GetStorySquareAsync_FiltersByCurrentLanguageAndPreservesCountOrderAndPaging()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("en");

        InsertStory(db, "own-en", CurrentUserId, "en", 99, 400, "own");
        InsertStory(db, "old-en", 8, "en", 2, 100, "old");
        InsertStory(db, "new-en", 9, "en", 2, 200, "new");
        InsertStory(db, "top-es", 10, "es", 100, 300, "top");

        StoryService service = CreateService(db, userRepository.Object);

        var firstPage = await service.GetStorySquareAsync(CurrentUserId, 1, 1);
        var secondPage = await service.GetStorySquareAsync(CurrentUserId, 1, 2);

        firstPage.DataList!.Select(story => story.Content).Should().Equal("new-en");
        firstPage.TotalCount.Should().Be(2);
        secondPage.DataList!.Select(story => story.Content).Should().Equal("old-en");
        secondPage.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task GetStorySquareAsync_ReadsTheCurrentLanguageForEachRequest()
    {
        using SqlSugarClient db = CreateDatabase();
        User user = new() { Id = CurrentUserId, CurrentLearningLanguage = "en" };
        Mock<IUserRepository> userRepository = new();
        userRepository
            .Setup(repository => repository.GetByIdAsync(CurrentUserId))
            .ReturnsAsync(user);

        InsertStory(db, "english-story", 8, "en", 1, 100, "english");
        InsertStory(db, "spanish-story", 9, "es", 1, 100, "spanish");

        StoryService service = CreateService(db, userRepository.Object);

        var englishPage = await service.GetStorySquareAsync(CurrentUserId, 10, 1);
        user.CurrentLearningLanguage = "es";
        var spanishPage = await service.GetStorySquareAsync(CurrentUserId, 10, 1);

        englishPage.DataList!.Select(story => story.Content).Should().Equal("english-story");
        spanishPage.DataList!.Select(story => story.Content).Should().Equal("spanish-story");
        userRepository.Verify(repository => repository.GetByIdAsync(CurrentUserId), Times.Exactly(2));
    }

    [Fact]
    public async Task GetStorySquareAsync_WhenNoStoryMatchesLanguage_ReturnsEmptyPage()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("fr");

        InsertStory(db, "english-story", 8, "en", 1, 100);
        InsertStory(db, "spanish-story", 9, "es", 1, 200);

        StoryService service = CreateService(db, userRepository.Object);

        var result = await service.GetStorySquareAsync(CurrentUserId, 10, 1);

        result.DataList.Should().BeEmpty();
        result.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task GetStorySquareAsync_PrefersReaderNativeGlossBeforeFavorites()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("es", "zh-CN");

        InsertStory(db, "popular-english-gloss", 8, "es", 100, 200, "hola", "en");
        InsertStory(db, "native-gloss", 9, "es", 1, 100, "hola", "zh-CN");

        StoryService service = CreateService(db, userRepository.Object);

        var result = await service.GetStorySquareAsync(CurrentUserId, 10, 1);

        result.DataList!.Select(story => story.Content).Should().Equal("native-gloss");
        result.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task GetStorySquareAsync_ExcludesOwnedSetsAndRanksFallbackVariantsByFavoriteNewestAndId()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("es", "zh-CN");

        InsertStory(db, "owned-hola", CurrentUserId, "es", 0, 500, "hola", "zh-CN");
        InsertStory(db, "hidden-other-hola", 8, "es", 100, 600, "hola", "en");
        InsertStory(db, "fallback-old", 9, "es", 2, 100, "adios", "en");
        InsertStory(db, "fallback-new", 10, "es", 2, 200, "adios", "en");
        InsertStory(db, "same-time-lower-id", 11, "es", 1, 300, "gracias", "en");
        long higherId = InsertStory(db, "same-time-higher-id", 12, "es", 1, 300, "gracias", "en");

        StoryService service = CreateService(db, userRepository.Object);

        var result = await service.GetStorySquareAsync(CurrentUserId, 10, 1);

        result.DataList!.Select(story => story.Content).Should().Equal("fallback-new", "same-time-higher-id");
        result.DataList!.Single(story => story.Content == "same-time-higher-id").Id.Should().Be(higherId);
        result.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task GetStorySquareAsync_UsesIdAsFinalPagingTiebreaker()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("es", "zh-CN");

        InsertStory(db, "first-set", 8, "es", 1, 100, "first", "en");
        long secondSetId = InsertStory(db, "second-set", 9, "es", 1, 100, "second", "en");

        StoryService service = CreateService(db, userRepository.Object);

        var firstPage = await service.GetStorySquareAsync(CurrentUserId, 1, 1);
        var secondPage = await service.GetStorySquareAsync(CurrentUserId, 1, 2);

        firstPage.DataList!.Single().Content.Should().Be("second-set");
        firstPage.DataList!.Single().Id.Should().Be(secondSetId);
        secondPage.DataList!.Single().Content.Should().Be("first-set");
        firstPage.DataList!.Select(story => story.Id)
            .Intersect(secondPage.DataList!.Select(story => story.Id))
            .Should().BeEmpty();
        firstPage.TotalCount.Should().Be(2);
        secondPage.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task GetStorySquareAsync_UsesHexForExactWordSetsUnderAccentInsensitiveCollation()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("es", "en");

        InsertStory(db, "accent-año", 8, "es", 1, 100, "año", "en");
        InsertStory(db, "accent-ano", 9, "es", 1, 200, "ano", "en");
        InsertStory(db, "owned-mañana", CurrentUserId, "es", 0, 300, "mañana", "en");
        InsertStory(db, "other-manana", 10, "es", 1, 400, "manana", "en");

        db.Ado.GetInt("SELECT COUNT(*) FROM Stories WHERE Content = 'accent-año' AND StoryWords = 'ano'")
            .Should().Be(1, "the fixture collation must fold accents for the control comparison");
        db.Ado.GetInt("SELECT COUNT(*) FROM Stories WHERE Content = 'other-manana' AND StoryWords = 'mañana'")
            .Should().Be(1, "the fixture collation must also fold accents for owned-set control comparisons");

        StoryService service = CreateService(db, userRepository.Object);

        var result = await service.GetStorySquareAsync(CurrentUserId, 10, 1);

        result.DataList!.Select(story => story.Content)
            .Should().BeEquivalentTo("accent-año", "accent-ano", "other-manana");
        result.TotalCount.Should().Be(3);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_PersistsUsersNativeLanguage()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "ja", "es");

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(102L);

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object);

        List<Story> result = await service.GenerateStoryWithWordsAsync(
            CurrentUserId,
            new List<string> { "hola" },
            "es");

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.NativeLanguage.Should().Be("ja");
        insertedStory.ProviderModelName.Should().Be("gpt-6-luna");
        result.Single().NativeLanguage.Should().Be("ja");
        result.Single().ProviderModelName.Should().Be("gpt-6-luna");
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_ReusesMostFavoritedThenNewestUnseenStory()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "zh-CN", "es");

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateConfiguredStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        CapturingLogger<StoryService> logger = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(103L);
        SetupStoryLookup(
            storyRepository,
            new Story
            {
                Id = 10,
                UserId = 8,
                Content = "older-favorite",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 5,
                CreatedAt = 100
            },
            new Story
            {
                Id = 11,
                UserId = 9,
                Content = "newer-favorite",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 5,
                CreatedAt = 200
            },
            new Story
            {
                Id = 12,
                UserId = 10,
                Content = "most-favorited",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 4,
                CreatedAt = 300
            });

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object,
            logger: logger);

        List<Story> result = await service.GenerateStoryWithWordsAsync(
            CurrentUserId,
            new List<string> { " hola ", "hola" },
            "es");

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.Id.Should().Be(103L);
        insertedStory.UserId.Should().Be(CurrentUserId);
        insertedStory.Content.Should().Be("newer-favorite");
        insertedStory.StoryWords.Should().Be("hola");
        insertedStory.LearningLanguage.Should().Be("es");
        insertedStory.NativeLanguage.Should().Be("zh-CN");
        insertedStory.ProviderModelName.Should().Be("gpt-6-luna");
        insertedStory.FavoriteCount.Should().Be(0);
        insertedStory.FirstReadAt.Should().BeNull();
        languageService.Verify(
            service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
        logger.Messages.Should().Contain(message =>
            message.Contains("Story batch reused", StringComparison.Ordinal) &&
            message.Contains("SourceStoryId: 11", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_ReusesRecentStoryAndPersistsStoryWordRelationships()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "zh-CN", "es");

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateConfiguredStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(104L);
        SetupStoryLookup(
            storyRepository,
            new Story
            {
                Id = 20,
                UserId = 8,
                Content = "recent-source",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 1,
                CreatedAt = 100
            });
        Mock<IRepositoryBase<StoryWord>> storyWordRepository = new();
        List<StoryWord> insertedStoryWords = new();
        storyWordRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<StoryWord>()))
            .Callback<StoryWord>(storyWord => insertedStoryWords.Add(storyWord))
            .ReturnsAsync(true);

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object,
            storyWordRepository.Object);

        List<Story> result = await service.GenerateStoryWithWordsAsync(CurrentUserId, null, "es");

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.Content.Should().Be("recent-source");
        insertedStory.StoryWords.Should().Be("hola");
        insertedStoryWords.Should().ContainSingle();
        insertedStoryWords.Single().StoryId.Should().Be(104L);
        insertedStoryWords.Single().WordCollectionId.Should().Be(1L);
        languageService.Verify(
            service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_WhenRequesterOwnsCandidateContent_CallsModel()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "zh-CN", "es");

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateConfiguredStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        CapturingLogger<StoryService> logger = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(105L);
        SetupStoryLookup(
            storyRepository,
            new Story
            {
                Id = 30,
                UserId = 8,
                Content = "already-owned-content",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 100,
                CreatedAt = 100
            },
            new Story
            {
                Id = 31,
                UserId = CurrentUserId,
                Content = "already-owned-content",
                StoryWords = "hola",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 0,
                CreatedAt = 200
            });

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object,
            logger: logger);

        List<Story> result = await service.GenerateStoryWithWordsAsync(
            CurrentUserId,
            new List<string> { "hola" },
            "es");

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.Content.Should().Be("Generated story");
        languageService.Verify(
            service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Once);
        logger.Messages.Should().Contain(message =>
            message.Contains("Story batch generated", StringComparison.Ordinal) &&
            message.Contains("StoryId: 105", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GenerateMultipleStoriesForUserAsync_ReusesMatchingDailyStory()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "zh-CN", "es");
        InsertAdditionalStoryGenerationWords(
            db,
            "zh-CN",
            "es",
            new List<string> { "adios", "gracias", "mundo", "por favor" });

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateConfiguredStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(107L);
        SetupStoryLookup(
            storyRepository,
            new Story
            {
                Id = 50,
                UserId = 8,
                Content = "daily-source",
                StoryWords = "adios, gracias, hola, mundo, por favor",
                LearningLanguage = "es",
                NativeLanguage = "zh-CN",
                ProviderModelName = "gpt-6-luna",
                FavoriteCount = 2,
                CreatedAt = 100
            });

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object);

        List<Story> result = await service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.UserId.Should().Be(CurrentUserId);
        insertedStory.Content.Should().Be("daily-source");
        insertedStory.StoryWords.Should().Be("adios, gracias, hola, mundo, por favor");
        languageService.Verify(
            service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_DoesNotReuseAnyDifferentStoryKey()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStoryGenerationUserAndWord(db, "en", "Polish");

        Mock<ILanguageService> languageService = CreateStoryLanguageService();
        Mock<IConfigurationService> configurationService = CreateConfiguredStoryConfigurationService();
        Mock<IRepositoryBase<Story>> storyRepository = new();
        Story? insertedStory = null;
        storyRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<Story>()))
            .Callback<Story>(story => insertedStory = story)
            .ReturnsAsync(106L);
        SetupStoryLookup(
            storyRepository,
            new Story
            {
                Id = 40,
                UserId = 8,
                Content = "different-learning-language",
                StoryWords = "año",
                LearningLanguage = "polish",
                NativeLanguage = "en",
                ProviderModelName = "gpt-6-luna"
            },
            new Story
            {
                Id = 41,
                UserId = 9,
                Content = "different-native-language",
                StoryWords = "año",
                LearningLanguage = "Polish",
                NativeLanguage = "EN",
                ProviderModelName = "gpt-6-luna"
            },
            new Story
            {
                Id = 42,
                UserId = 10,
                Content = "different-model",
                StoryWords = "año",
                LearningLanguage = "Polish",
                NativeLanguage = "en",
                ProviderModelName = "gpt-5-luna"
            },
            new Story
            {
                Id = 43,
                UserId = 11,
                Content = "different-word",
                StoryWords = "ano",
                LearningLanguage = "Polish",
                NativeLanguage = "en",
                ProviderModelName = "gpt-6-luna"
            },
            new Story
            {
                Id = 44,
                UserId = 12,
                Content = "null-native-language",
                StoryWords = "año",
                LearningLanguage = "Polish",
                NativeLanguage = null,
                ProviderModelName = "gpt-6-luna"
            });

        StoryService service = CreateGenerationService(
            db,
            languageService.Object,
            configurationService.Object,
            storyRepository.Object);

        List<Story> result = await service.GenerateStoryWithWordsAsync(
            CurrentUserId,
            new List<string> { "año" },
            "Polish");

        result.Should().ContainSingle();
        insertedStory.Should().NotBeNull();
        insertedStory!.Content.Should().Be("Generated story");
        languageService.Verify(
            service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1L)]
    public async Task GenerateStoryWithWordsAsync_WhenProviderFails_KeepsWordsForTheNextCall(long? previous)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, previous);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, request => request > 1);

        Func<Task> failingCall = () => service.GenerateStoryWithWordsAsync(CurrentUserId);

        await failingCall.Should().ThrowAsync<BusinessException>().WithMessage(ProviderFailureMessage);
        ReadStoryProgress(db).Should().Be(previous ?? 0);

        List<Story> stories = await service.GenerateStoryWithWordsAsync(CurrentUserId);

        stories.Should().ContainSingle();
        requests.Should().HaveCount(2);
        requests[1].Should().Be(requests[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1L)]
    public async Task GenerateMultipleStoriesForUserAsync_WhenProviderFails_KeepsWordsForTheNextCall(long? previous)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, previous);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, request => request > 1);

        (await service.GenerateMultipleStoriesForUserAsync(CurrentUserId)).Should().BeEmpty();
        ReadStoryProgress(db).Should().Be(previous ?? 0);

        List<Story> stories = await service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        stories.Should().ContainSingle();
        requests.Should().HaveCount(2);
        requests[1].Should().Be(requests[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateStories_WhenSecondBatchFails_NextCallUsesOnlyTheRemainingWords(bool manual)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 15);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, request => request != 2);
        Func<Task<List<Story>>> generate = manual
            ? () => service.GenerateStoryWithWordsAsync(CurrentUserId)
            : () => service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        (await generate()).Should().ContainSingle();
        (await generate()).Should().ContainSingle();

        requests.Should().Equal(
            "word01, word02, word03, word04, word05, word06, word07, word08, word09, word10",
            "word11, word12, word13, word14, word15",
            "word11, word12, word13, word14, word15");
    }

    [Fact]
    public async Task GenerateMultipleStoriesForUserAsync_LongWords_AreSplitToFitTheStoryWordsColumn()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 10);
        db.Ado.ExecuteCommand($"UPDATE WordCollection SET WordText = WordText || '{new string('x', 249)}'");
        List<string> words = db.Queryable<WordCollection>().Select(word => word.WordText).ToList();
        words.Should().HaveCount(10).And.OnlyContain(word => word.Length == 255);
        StoryService service = CreateGenerationService(db, new List<string>(), _ => true);

        List<Story> stories = await service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        stories.Should().HaveCountGreaterThan(1).And.OnlyContain(story => story.StoryWords.Length <= 1024);
        stories.SelectMany(story => story.StoryWords.Split(", ")).Should().BeEquivalentTo(words);
    }

    [Fact]
    public async Task GenerateMultipleStoriesForUserAsync_ShortWords_AreSplitByCount()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 25);
        StoryService service = CreateGenerationService(db, new List<string>(), _ => true);

        List<Story> stories = await service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        stories.Select(story => story.StoryWords.Split(", ").Length).Should().Equal(10, 10, 5);
    }

    [Theory]
    [InlineData(254, 1)] // 1024 characters when joined
    [InlineData(255, 2)] // 1025 characters when joined
    public async Task GenerateStoryWithWordsAsync_SplitsOnlyWhenTheJoinedWordsExceedTheColumn(
        int lastWordLength, int expectedStories)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 0);
        StoryService service = CreateGenerationService(db, new List<string>(), _ => true);
        List<string> words = new()
        {
            new string('a', 255), new string('b', 255), new string('c', 254), new string('d', lastWordLength)
        };

        List<Story> stories = await service.GenerateStoryWithWordsAsync(CurrentUserId, words);

        stories.Should().HaveCount(expectedStories);
        stories.Should().OnlyContain(story => story.StoryWords.Length <= 1024);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_WhenFirstBatchFails_DoesNotTryTheNextBatch()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 15);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, request => request != 1);

        Func<Task> act = () => service.GenerateStoryWithWordsAsync(CurrentUserId);

        await act.Should().ThrowAsync<BusinessException>().WithMessage(ProviderFailureMessage);
        requests.Should().ContainSingle();
        ReadStoryProgress(db).Should().Be(0);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_WordWithTwoExplanations_IsNotReusedAfterAPartialFailure()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 15);
        // word03 is added again, with another explanation, between word12 and word13.
        db.Ado.ExecuteCommand($"""
            INSERT INTO WordExplanations (
                Id, WordCollectionId, WordText, LearningLanguage, ExplanationLanguage,
                MarkdownExplanation, CreatedAt)
            VALUES (99, 3, 'word03', 'es', 'en', 'definition', 125);
            INSERT INTO UserWords (
                Id, UserId, WordCollectionId, WordExplanationId, Status, CreatedAt, UpdatedAt)
            VALUES (99, {CurrentUserId}, 3, 99, 0, 125, 125);
            """);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, request => request != 2);

        await service.GenerateStoryWithWordsAsync(CurrentUserId);
        await service.GenerateStoryWithWordsAsync(CurrentUserId);

        requests.Should().Equal(
            "word01, word02, word04, word05, word06, word07, word08, word09, word10, word11",
            "word03, word12, word13, word14, word15",
            "word03, word12, word13, word14, word15");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateStories_AfterFullSuccess_FindsNoEligibleWords(bool manual)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, _ => true);
        Func<Task<List<Story>>> generate = manual
            ? () => service.GenerateStoryWithWordsAsync(CurrentUserId)
            : () => service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        (await generate()).Should().ContainSingle();
        (await generate()).Should().BeEmpty();

        requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateStories_AfterSwitchingLanguageAndBack_UsesTheWordsAddedBeforeTheSwitch(bool manual)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 11);
        db.Ado.ExecuteCommand("""
            UPDATE WordExplanations SET LearningLanguage = CASE WHEN Id <= 6 THEN 'de' ELSE 'en' END;
            UPDATE UserWords SET CreatedAt = CASE WHEN Id <= 6 THEN 100 ELSE 200 END;
            """);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, _ => true);
        Func<Task> generate = manual
            ? () => service.GenerateStoryWithWordsAsync(CurrentUserId)
            : () => service.GenerateStoriesForEligibleUsersAsync();

        foreach (string language in new[] { "en", "de", "en" })
        {
            SetLearningLanguage(db, language);
            await generate();
            await generate();
        }

        requests.Should().Equal(
            "word07, word08, word09, word10, word11",
            "word01, word02, word03, word04, word05, word06");
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_ForAnotherStoryLanguage_SavesProgressForTheLanguageOfTheWords()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7);
        List<string> requests = new();
        StoryService service = CreateGenerationService(db, requests, _ => true);

        (await service.GenerateStoryWithWordsAsync(CurrentUserId, null, "fr")).Should().ContainSingle();
        (await service.GenerateStoryWithWordsAsync(CurrentUserId, null, "fr")).Should().BeEmpty();

        requests.Should().ContainSingle();
        ReadStoryProgress(db, "es").Should().NotBeNull();
        ReadStoryProgress(db, "fr").Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1L)]
    public async Task GenerateStoryWithWordsAsync_WhenAnotherRunTakesTheWordsFirst_MakesNoAiCall(long? previous)
    {
        const long otherRunStartedAt = 500;
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, previous);
        List<string> requests = new();
        // The rate limiter is called after the words are read and before they are claimed.
        Mock<IStoryGenerationRateLimiter> rateLimiter = new();
        rateLimiter.Setup(limiter => limiter.TryAcquire(CurrentUserId)).Returns(() =>
        {
            db.Ado.ExecuteCommand(
                $"INSERT OR REPLACE INTO UserStoryProgress VALUES ({CurrentUserId}, 'es', {otherRunStartedAt})");
            return true;
        });
        StoryService service = CreateGenerationService(db, requests, _ => true, rateLimiter.Object);

        Func<Task> act = () => service.GenerateStoryWithWordsAsync(CurrentUserId);

        await act.Should().ThrowAsync<BusinessException>().WithMessage(ProviderFailureMessage);
        requests.Should().BeEmpty();
        ReadStoryProgress(db).Should().Be(otherRunStartedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GenerateMultipleStoriesForUserAsync_KeepsUserChangesMadeDuringGeneration(bool providerWorks)
    {
        const long newerGenerationAt = 99_999_999_999;
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7);
        StoryService service = CreateGenerationService(db, new List<string>(), _ =>
        {
            db.Ado.ExecuteCommand($"""
                UPDATE Users SET CurrentLearningLanguage = 'fr' WHERE Id = {CurrentUserId};
                UPDATE UserStoryProgress SET LastStoryGenerationAt = {newerGenerationAt};
                """);
            return providerWorks;
        });

        await service.GenerateMultipleStoriesForUserAsync(CurrentUserId);

        User user = db.Queryable<User>().Single(u => u.Id == CurrentUserId);
        user.CurrentLearningLanguage.Should().Be("fr");
        ReadStoryProgress(db).Should().Be(newerGenerationAt);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_WhenOnlyTheLanguageChangesDuringAFailure_RestoresAndKeepsTheLanguage()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, 1);
        StoryService service = CreateGenerationService(db, new List<string>(), _ =>
        {
            db.Ado.ExecuteCommand($"UPDATE Users SET CurrentLearningLanguage = 'fr' WHERE Id = {CurrentUserId}");
            return false;
        });

        Func<Task> act = () => service.GenerateStoryWithWordsAsync(CurrentUserId);

        await act.Should().ThrowAsync<BusinessException>();
        User user = db.Queryable<User>().Single(u => u.Id == CurrentUserId);
        user.CurrentLearningLanguage.Should().Be("fr");
        ReadStoryProgress(db).Should().Be(1);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_WhenCustomWordsFail_LeavesStoryProgressAlone()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, 1);
        StoryService service = CreateGenerationService(db, new List<string>(), _ => false);

        Func<Task> act = () => service.GenerateStoryWithWordsAsync(CurrentUserId, new List<string> { "hola" });

        await act.Should().ThrowAsync<BusinessException>().WithMessage(ProviderFailureMessage);
        ReadStoryProgress(db).Should().Be(1);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_OverTheHourlyLimit_MakesNoAiCallUntilTheWindowPasses()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7, 1);
        List<string> requests = new();
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        StoryService service = CreateGenerationService(db, requests, _ => true, CreateRateLimiter(2, clock));
        List<string> customWords = new() { "hola" };

        await service.GenerateStoryWithWordsAsync(CurrentUserId, customWords);
        await service.GenerateStoryWithWordsAsync(CurrentUserId, customWords);
        Func<Task> act = () => service.GenerateStoryWithWordsAsync(CurrentUserId);

        (await act.Should().ThrowAsync<BusinessException>())
            .Which.ErrorCode.Should().Be(StoryConstants.GenerationRateLimitExceededErrorCode);
        requests.Should().HaveCount(2);
        ReadStoryProgress(db).Should().Be(1, "a refused request must leave the new words eligible");

        clock.Advance(TimeSpan.FromHours(1));

        (await service.GenerateStoryWithWordsAsync(CurrentUserId)).Should().ContainSingle();
        requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task GenerateStoryWithWordsAsync_RequestsWithoutUsableWords_DoNotCountTowardsTheLimit()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 0);
        List<string> requests = new();
        StoryService service = CreateGenerationService(
            db, requests, _ => true, CreateRateLimiter(1, TimeProvider.System));
        List<string> tooManyWords = Enumerable
            .Repeat("hola", StoryConstants.MaxCustomWordsPerRequest + 1).ToList();

        (await service.GenerateStoryWithWordsAsync(CurrentUserId)).Should().BeEmpty();
        (await service.GenerateStoryWithWordsAsync(CurrentUserId, new List<string> { " " })).Should().BeEmpty();
        (await service.GenerateStoryWithWordsAsync(CurrentUserId, tooManyWords)).Should().BeEmpty();

        (await service.GenerateStoryWithWordsAsync(CurrentUserId, new List<string> { "hola" }))
            .Should().ContainSingle();
        requests.Should().ContainSingle();
    }

    [Fact]
    public async Task GenerateStoriesForEligibleUsersAsync_IgnoresTheManualLimit()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, 7);
        List<string> requests = new();
        StoryGenerationRateLimiter rateLimiter = CreateRateLimiter(1, TimeProvider.System);
        rateLimiter.TryAcquire(CurrentUserId).Should().BeTrue();
        StoryService service = CreateGenerationService(db, requests, _ => true, rateLimiter);

        await service.GenerateStoriesForEligibleUsersAsync();

        requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(7, ProviderFailureMessage)]
    [InlineData(0, "Unable to generate stories. Please ensure you have recent vocabulary words or provide custom words.")]
    public async Task Generate_TellsProviderFailureFromMissingWords(int wordCount, string expectedMessage)
    {
        using SqlSugarClient db = CreateDatabase();
        InsertNewWords(db, wordCount);
        Mock<ICurrentUser> currentUser = new();
        currentUser.SetupGet(user => user.Id).Returns(CurrentUserId);
        StoriesController controller = new(
            CreateGenerationService(db, new List<string>(), _ => false),
            currentUser.Object);

        Func<Task> act = () => controller.Generate();

        await act.Should().ThrowAsync<BusinessException>().WithMessage(expectedMessage);
    }

    [Fact]
    public async Task GetUserStoriesAndFavoritesAsync_ReturnEveryLanguage()
    {
        using SqlSugarClient db = CreateDatabase();
        Mock<IUserRepository> userRepository = CreateUserRepository("en");

        InsertStory(db, "my-english-story", CurrentUserId, "en", 0, 100);
        InsertStory(db, "my-spanish-story", CurrentUserId, "es", 0, 200);
        long favoriteEnglishStoryId = InsertStory(db, "favorite-english-story", 8, "en", 1, 300);
        long favoriteSpanishStoryId = InsertStory(db, "favorite-spanish-story", 9, "es", 1, 400);
        InsertFavorite(db, favoriteEnglishStoryId, 100);
        InsertFavorite(db, favoriteSpanishStoryId, 200);

        StoryService service = CreateService(db, userRepository.Object);

        var myStories = await service.GetUserStoriesAsync(CurrentUserId, 10, 1);
        var favorites = await service.GetUserFavoriteStoriesAsync(CurrentUserId, 10, 1);

        myStories.DataList!.Select(story => story.Content)
            .Should().BeEquivalentTo("my-english-story", "my-spanish-story");
        favorites.DataList!.Select(story => story.Content)
            .Should().BeEquivalentTo("favorite-english-story", "favorite-spanish-story");
    }

    [Fact]
    public async Task GetUserStoriesAsync_PagesStoriesFromTheSameSecondByHighestId()
    {
        using SqlSugarClient db = CreateDatabase();
        InsertStory(db, "newest", CurrentUserId, "en", 0, 300);
        InsertStory(db, "tie-1", CurrentUserId, "en", 0, 200);
        InsertStory(db, "tie-2", CurrentUserId, "en", 0, 200);
        InsertStory(db, "tie-3", CurrentUserId, "en", 0, 200);
        InsertStory(db, "oldest", CurrentUserId, "en", 0, 100);
        StoryService service = CreateService(db, CreateUserRepository("en").Object);

        List<string> contents = await ReadPagesAsync(page => service.GetUserStoriesAsync(CurrentUserId, 2, page));

        contents.Should().Equal("newest", "tie-3", "tie-2", "tie-1", "oldest");
    }

    [Fact]
    public async Task GetUserFavoriteStoriesAsync_PagesFavoritesFromTheSameSecondByHighestFavoriteId()
    {
        using SqlSugarClient db = CreateDatabase();
        // Story IDs run opposite to favorite IDs, so sorting ties by story ID gives another order.
        long oldest = InsertStory(db, "oldest", 8, "en", 1, 100);
        long tie3 = InsertStory(db, "tie-3", 8, "en", 1, 100);
        long tie2 = InsertStory(db, "tie-2", 8, "en", 1, 100);
        long tie1 = InsertStory(db, "tie-1", 8, "en", 1, 100);
        long newest = InsertStory(db, "newest", 8, "en", 1, 100);
        InsertFavorite(db, newest, 300);
        InsertFavorite(db, tie1, 200);
        InsertFavorite(db, tie2, 200);
        InsertFavorite(db, tie3, 200);
        InsertFavorite(db, oldest, 100);
        StoryService service = CreateService(db, CreateUserRepository("en").Object);

        List<string> contents = await ReadPagesAsync(page => service.GetUserFavoriteStoriesAsync(CurrentUserId, 2, page));

        contents.Should().Equal("newest", "tie-3", "tie-2", "tie-1", "oldest");
    }

    private static async Task<List<string>> ReadPagesAsync(Func<int, Task<PageData<StoryDto>>> readPage)
    {
        List<string> contents = new();
        for (int page = 1; page <= 3; page++)
        {
            contents.AddRange((await readPage(page)).DataList!.Select(story => story.Content));
        }

        return contents;
    }

    private static StoryService CreateService(SqlSugarClient db, IUserRepository userRepository)
    {
        return new StoryService(
            db,
            userRepository,
            Mock.Of<ILanguageService>(),
            Mock.Of<IConfigurationService>(),
            NullLogger<StoryService>.Instance,
            Mock.Of<IRepositoryBase<Story>>(),
            Mock.Of<IRepositoryBase<StoryWord>>(),
            Mock.Of<IRepositoryBase<UserFavoriteStory>>(),
            Mock.Of<IRepositoryBase<UserStoryRead>>(),
            Mock.Of<IRepositoryBase<UserStoryProgress>>(),
            Mock.Of<IStoryGenerationRateLimiter>());
    }

    private static StoryService CreateGenerationService(
        SqlSugarClient db,
        ILanguageService languageService,
        IConfigurationService configurationService,
        IRepositoryBase<Story> storyRepository,
        IRepositoryBase<StoryWord>? storyWordRepository = null,
        ILogger<StoryService>? logger = null,
        IStoryGenerationRateLimiter? rateLimiter = null)
    {
        return new StoryService(
            db,
            new UserRepository(db),
            languageService,
            configurationService,
            logger ?? NullLogger<StoryService>.Instance,
            storyRepository,
            storyWordRepository ?? Mock.Of<IRepositoryBase<StoryWord>>(),
            Mock.Of<IRepositoryBase<UserFavoriteStory>>(),
            Mock.Of<IRepositoryBase<UserStoryRead>>(),
            new RepositoryBase<UserStoryProgress>(db),
            rateLimiter ?? Mock.Of<IStoryGenerationRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())));
    }

    /// <summary>
    /// Creates a service whose AI provider records each word list in <paramref name="requests"/> and
    /// succeeds when <paramref name="succeeds"/> returns true for the 1-based request number.
    /// </summary>
    private static StoryService CreateGenerationService(
        SqlSugarClient db,
        List<string> requests,
        Func<int, bool> succeeds,
        IStoryGenerationRateLimiter? rateLimiter = null)
    {
        Mock<ILanguageService> languageService = new();
        languageService
            .Setup(service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()))
            .ReturnsAsync((string words, string _, string _) =>
            {
                requests.Add(words);
                return succeeds(requests.Count)
                    ? new StoryResult { IsSuccess = true, Content = "Generated story", ModelName = "gpt-6-luna" }
                    : new StoryResult { IsSuccess = false, ErrorMessage = "provider down" };
            });
        return CreateGenerationService(
            db,
            languageService.Object,
            CreateStoryConfigurationService().Object,
            Mock.Of<IRepositoryBase<Story>>(),
            rateLimiter: rateLimiter);
    }

    private static StoryGenerationRateLimiter CreateRateLimiter(int limit, TimeProvider clock)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [StoryConstants.GenerationRateLimitConfigKey] = limit.ToString()
            })
            .Build();
        return new StoryGenerationRateLimiter(configuration, clock);
    }

    /// <summary>
    /// Inserts the user and words "word01", "word02", ... added at 10, 20, ...
    /// </summary>
    private static void InsertNewWords(SqlSugarClient db, int count, long? progress = null)
    {
        InsertStoryGenerationUserAndWord(db, "zh-CN", "es");
        InsertAdditionalStoryGenerationWords(
            db, "zh-CN", "es", Enumerable.Range(2, Math.Max(count - 1, 0)).Select(id => $"word{id:00}").ToList());
        db.Ado.ExecuteCommand($"""
            UPDATE WordCollection SET WordText = 'word01' WHERE Id = 1;
            UPDATE UserWords SET CreatedAt = Id * 10;
            DELETE FROM UserWords WHERE Id > {count};
            """);
        if (progress != null)
        {
            db.Ado.ExecuteCommand($"INSERT INTO UserStoryProgress VALUES ({CurrentUserId}, 'es', {progress})");
        }
    }

    private static long? ReadStoryProgress(SqlSugarClient db, string learningLanguage = "es")
    {
        return db.Queryable<UserStoryProgress>()
            .Where(progress => progress.UserId == CurrentUserId && progress.LearningLanguage == learningLanguage)
            .ToList()
            .SingleOrDefault()?.LastStoryGenerationAt;
    }

    private static void SetLearningLanguage(SqlSugarClient db, string learningLanguage)
    {
        db.Ado.ExecuteCommand(
            $"UPDATE Users SET CurrentLearningLanguage = '{learningLanguage}' WHERE Id = {CurrentUserId}");
    }

    private static void InsertAdditionalStoryGenerationWords(
        SqlSugarClient db,
        string nativeLanguage,
        string learningLanguage,
        IReadOnlyList<string> words)
    {
        for (int index = 0; index < words.Count; index++)
        {
            int id = index + 2;
            string word = words[index];
            db.Ado.ExecuteCommand($"""
                INSERT INTO WordCollection (Id, WordText, QueryCount, CreatedAt, UpdatedAt, DeletedAt)
                VALUES ({id}, '{word}', 0, {id}, NULL, NULL);
                INSERT INTO WordExplanations (
                    Id, WordCollectionId, WordText, LearningLanguage, ExplanationLanguage,
                    MarkdownExplanation, AnnotatedMarkdownExplanation, Pronunciation,
                    Definitions, Examples, CreatedAt, ProviderModelName)
                VALUES ({id}, {id}, '{word}', '{learningLanguage}', '{nativeLanguage}',
                        'definition', NULL, NULL, NULL, NULL, {id}, 'test-model');
                INSERT INTO UserWords (
                    Id, UserId, WordCollectionId, WordExplanationId, Status, CreatedAt, UpdatedAt)
                VALUES ({id}, {CurrentUserId}, {id}, {id}, 0, {id}, {id});
                """);
        }
    }

    private static Mock<ILanguageService> CreateStoryLanguageService()
    {
        Mock<ILanguageService> languageService = new();
        languageService
            .Setup(service => service.GetStoryWithFallbackAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()))
            .ReturnsAsync(new StoryResult
            {
                IsSuccess = true,
                Content = "Generated story",
                ModelName = "gpt-6-luna"
            });
        return languageService;
    }

    private static Mock<IConfigurationService> CreateStoryConfigurationService()
    {
        Mock<IConfigurationService> configurationService = new();
        configurationService
            .Setup(service => service.GetLanguageName(It.IsAny<string>()))
            .Returns((string code) => code switch
            {
                "es" => "Spanish",
                "zh-CN" => "Chinese",
                "ja" => "Japanese",
                _ => code
            });
        return configurationService;
    }

    private static Mock<IConfigurationService> CreateConfiguredStoryConfigurationService(
        string modelName = "gpt-6-luna")
    {
        Mock<IConfigurationService> configurationService = CreateStoryConfigurationService();
        configurationService
            .SetupGet(service => service.Agents)
            .Returns(new List<Agent> { new() { ModelName = modelName } });
        return configurationService;
    }

    private static void SetupStoryLookup(
        Mock<IRepositoryBase<Story>> storyRepository,
        params Story[] stories)
    {
        storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(),
                null,
                true))
            .ReturnsAsync(stories.ToList());
    }

    private static Mock<IUserRepository> CreateUserRepository(string currentLearningLanguage, string nativeLanguage = "en")
    {
        Mock<IUserRepository> userRepository = new();
        userRepository
            .Setup(repository => repository.GetByIdAsync(CurrentUserId))
            .ReturnsAsync(new User
            {
                Id = CurrentUserId,
                CurrentLearningLanguage = currentLearningLanguage,
                NativeLanguage = nativeLanguage
            });
        return userRepository;
    }

    private static SqlSugarClient CreateDatabase()
    {
        SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        connection.CreateCollation("ACCENT_NOCASE", CompareAccentInsensitive);

        SqlSugarClient db = new(new ConnectionConfig
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = false,
            InitKeyType = InitKeyType.Attribute
        });
        db.Ado.Connection = connection;

        db.Ado.ExecuteCommand("""
            CREATE TABLE Stories (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Content TEXT NOT NULL,
                StoryWords TEXT COLLATE ACCENT_NOCASE NOT NULL,
                LearningLanguage TEXT NOT NULL,
                NativeLanguage TEXT NULL,
                FavoriteCount INTEGER NOT NULL,
                ProviderModelName TEXT NULL,
                CreatedAt INTEGER NOT NULL
            );
            CREATE TABLE UserFavoriteStories (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                StoryId INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL
            );
            CREATE TABLE UserStoryReads (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                StoryId INTEGER NOT NULL,
                FirstReadAt INTEGER NOT NULL
            );
            CREATE TABLE Users (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Email TEXT NOT NULL,
                EmailVerified INTEGER NOT NULL,
                Salt TEXT NOT NULL,
                Gravatar TEXT NOT NULL,
                PasswordHash TEXT NOT NULL,
                SessionVersion INTEGER NOT NULL DEFAULT 0,
                NativeLanguage TEXT NOT NULL,
                CurrentLearningLanguage TEXT NOT NULL,
                LanguageSetupCompleted INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NULL,
                DeletedAt INTEGER NULL,
                LastStoryGenerationAt INTEGER NULL
            );
            CREATE TABLE UserStoryProgress (
                UserId INTEGER NOT NULL,
                LearningLanguage TEXT NOT NULL,
                LastStoryGenerationAt INTEGER NOT NULL,
                PRIMARY KEY (UserId, LearningLanguage)
            );
            CREATE TABLE WordCollection (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WordText TEXT NOT NULL,
                QueryCount INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NULL,
                DeletedAt INTEGER NULL
            );
            CREATE TABLE WordExplanations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WordCollectionId INTEGER NOT NULL,
                WordText TEXT NOT NULL,
                LearningLanguage TEXT NOT NULL,
                ExplanationLanguage TEXT NOT NULL,
                MarkdownExplanation TEXT NOT NULL,
                AnnotatedMarkdownExplanation TEXT NULL,
                Pronunciation TEXT NULL,
                Definitions TEXT NULL,
                Examples TEXT NULL,
                CreatedAt INTEGER NOT NULL,
                ProviderModelName TEXT NULL
            );
            CREATE TABLE UserWords (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                WordCollectionId INTEGER NOT NULL,
                WordExplanationId INTEGER NOT NULL,
                Status INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NOT NULL,
                ReviewLevel INTEGER NOT NULL DEFAULT 0,
                SeenCount INTEGER NOT NULL DEFAULT 0,
                NextDueDate INTEGER NOT NULL DEFAULT 0,
                LastGradedDate INTEGER NULL
            );
            """);

        return db;
    }

    private static void InsertStoryGenerationUserAndWord(
        SqlSugarClient db,
        string nativeLanguage,
        string learningLanguage)
    {
        db.Ado.ExecuteCommand($"""
            INSERT INTO Users (
                Id, Email, EmailVerified, Salt, Gravatar, PasswordHash,
                NativeLanguage, CurrentLearningLanguage, LanguageSetupCompleted,
                CreatedAt, UpdatedAt, DeletedAt, LastStoryGenerationAt)
            VALUES ({CurrentUserId}, 'story-test@example.com', 1, 'salt', '', 'hash',
                    '{nativeLanguage}', '{learningLanguage}', 1, 1, NULL, NULL, NULL);
            INSERT INTO WordCollection (Id, WordText, QueryCount, CreatedAt, UpdatedAt, DeletedAt)
            VALUES (1, 'hola', 0, 1, NULL, NULL);
            INSERT INTO WordExplanations (
                Id, WordCollectionId, WordText, LearningLanguage, ExplanationLanguage,
                MarkdownExplanation, AnnotatedMarkdownExplanation, Pronunciation,
                Definitions, Examples, CreatedAt, ProviderModelName)
            VALUES (1, 1, 'hola', '{learningLanguage}', '{nativeLanguage}',
                    'hello', NULL, NULL, NULL, NULL, 1, 'test-model');
            INSERT INTO UserWords (
                Id, UserId, WordCollectionId, WordExplanationId, Status, CreatedAt, UpdatedAt)
            VALUES (1, {CurrentUserId}, 1, 1, 0, 1, 1);
            """);
    }

    private static long InsertStory(
        SqlSugarClient db,
        string content,
        int userId,
        string learningLanguage,
        int favoriteCount,
        long createdAt,
        string storyWords = "word",
        string? nativeLanguage = null)
    {
        db.Insertable(new Story
        {
            UserId = userId,
            Content = content,
            StoryWords = storyWords,
            LearningLanguage = learningLanguage,
            NativeLanguage = nativeLanguage,
            FavoriteCount = favoriteCount,
            CreatedAt = createdAt
        }).ExecuteCommand();

        return db.Queryable<Story>()
            .Where(story => story.Content == content)
            .Select(story => story.Id)
            .Single();
    }

    private static int CompareAccentInsensitive(string? left, string? right)
    {
        return string.Compare(
            RemoveDiacritics(left ?? string.Empty),
            RemoveDiacritics(right ?? string.Empty),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string RemoveDiacritics(string value)
    {
        string normalized = value.Normalize(NormalizationForm.FormD);
        StringBuilder builder = new(normalized.Length);
        foreach (char character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static void InsertFavorite(SqlSugarClient db, long storyId, long createdAt)
    {
        db.Insertable(new UserFavoriteStory
        {
            UserId = CurrentUserId,
            StoryId = storyId,
            CreatedAt = createdAt
        }).ExecuteCommand();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
