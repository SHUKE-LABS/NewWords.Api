using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Api.Framework;
using FluentAssertions;
using LLM;
using LLM.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class StoryServiceTests
{
    private const int CurrentUserId = 7;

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
            Mock.Of<IRepositoryBase<UserStoryRead>>());
    }

    private static StoryService CreateGenerationService(
        SqlSugarClient db,
        ILanguageService languageService,
        IConfigurationService configurationService,
        IRepositoryBase<Story> storyRepository,
        IRepositoryBase<StoryWord>? storyWordRepository = null,
        ILogger<StoryService>? logger = null)
    {
        return new StoryService(
            db,
            Mock.Of<IUserRepository>(),
            languageService,
            configurationService,
            logger ?? NullLogger<StoryService>.Instance,
            storyRepository,
            storyWordRepository ?? Mock.Of<IRepositoryBase<StoryWord>>(),
            Mock.Of<IRepositoryBase<UserFavoriteStory>>(),
            Mock.Of<IRepositoryBase<UserStoryRead>>());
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
                NativeLanguage TEXT NOT NULL,
                CurrentLearningLanguage TEXT NOT NULL,
                LanguageSetupCompleted INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NULL,
                DeletedAt INTEGER NULL,
                LastStoryGenerationAt INTEGER NULL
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
                UpdatedAt INTEGER NOT NULL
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
