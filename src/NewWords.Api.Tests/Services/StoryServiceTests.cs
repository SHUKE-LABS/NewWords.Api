using Api.Framework;
using FluentAssertions;
using LLM;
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

        InsertStory(db, "own-en", CurrentUserId, "en", 99, 400);
        InsertStory(db, "old-en", 8, "en", 2, 100);
        InsertStory(db, "new-en", 9, "en", 2, 200);
        InsertStory(db, "top-es", 10, "es", 100, 300);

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

        InsertStory(db, "english-story", 8, "en", 1, 100);
        InsertStory(db, "spanish-story", 9, "es", 1, 100);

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

    private static Mock<IUserRepository> CreateUserRepository(string currentLearningLanguage)
    {
        Mock<IUserRepository> userRepository = new();
        userRepository
            .Setup(repository => repository.GetByIdAsync(CurrentUserId))
            .ReturnsAsync(new User
            {
                Id = CurrentUserId,
                CurrentLearningLanguage = currentLearningLanguage
            });
        return userRepository;
    }

    private static SqlSugarClient CreateDatabase()
    {
        SqlSugarClient db = new(new ConnectionConfig
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = false,
            InitKeyType = InitKeyType.Attribute
        });

        db.Ado.ExecuteCommand("""
            CREATE TABLE Stories (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Content TEXT NOT NULL,
                StoryWords TEXT NOT NULL,
                LearningLanguage TEXT NOT NULL,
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
        long createdAt)
    {
        db.Insertable(new Story
        {
            UserId = userId,
            Content = content,
            StoryWords = "word",
            LearningLanguage = learningLanguage,
            FavoriteCount = favoriteCount,
            CreatedAt = createdAt
        }).ExecuteCommand();

        return db.Queryable<Story>()
            .Where(story => story.Content == content)
            .Select(story => story.Id)
            .Single();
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
