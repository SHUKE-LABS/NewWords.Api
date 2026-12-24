using System.Globalization;
using System.Text;
using Api.Framework;
using FluentAssertions;
using LLM;
using Microsoft.Data.Sqlite;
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
            """);

        return db;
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
}
