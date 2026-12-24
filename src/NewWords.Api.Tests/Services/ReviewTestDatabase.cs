using Api.Framework;
using LLM;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// A SQLite file with the tables the review loop and adding words use, and services on real repositories.
/// </summary>
internal sealed class ReviewTestDatabase : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"newwords-review-{Guid.NewGuid():N}.db");

    public ReviewTestDatabase()
    {
        Db = Connect();
        Db.Ado.ExecuteCommand("""
            CREATE TABLE WordCollection (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                WordText TEXT NOT NULL UNIQUE,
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
                LastGradedDate INTEGER NULL,
                UNIQUE (UserId, WordExplanationId)
            );
            CREATE TABLE WordLookupForm (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Form TEXT NOT NULL,
                LearningLanguage TEXT NOT NULL,
                ExplanationLanguage TEXT NOT NULL,
                WordCollectionId INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NOT NULL,
                UNIQUE (Form, LearningLanguage, ExplanationLanguage)
            );
            """);
    }

    public SqlSugarClient Db { get; }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));

    public Mock<ILanguageService> LanguageService { get; } = new();

    public SqlSugarClient Connect() => new(new ConnectionConfig
    {
        ConnectionString = $"DataSource={_path};Default Timeout=30",
        DbType = DbType.Sqlite,
        IsAutoCloseConnection = false
    });

    public void Dispose()
    {
        Db.Dispose();
        File.Delete(_path);
    }

    public ReviewService CreateReviewService(ISqlSugarClient? db = null) => new(new UserWordRepository(db ?? Db), Clock);

    /// <summary>Limiters that are not passed in allow every request.</summary>
    public VocabularyService CreateVocabularyService(
        IWordAddRateLimiter? addRateLimiter = null,
        IWordLookupRateLimiter? lookupRateLimiter = null,
        int freeWordCap = EntitlementConstants.DefaultFreeWordCap)
    {
        var configuration = new Mock<IConfigurationService>();
        configuration.Setup(c => c.GetLanguageName("en")).Returns("English");
        configuration.Setup(c => c.GetLanguageName("zh")).Returns("Chinese");
        var entitlement = new Mock<IEntitlementService>();
        entitlement.Setup(e => e.FreeWordCap).Returns(freeWordCap);
        return new VocabularyService(
            Db,
            LanguageService.Object,
            configuration.Object,
            NullLogger<VocabularyService>.Instance,
            new RepositoryBase<WordCollection>(Db),
            new RepositoryBase<WordExplanation>(Db),
            new RepositoryBase<WordLookupForm>(Db),
            new UserWordRepository(Db),
            entitlement.Object,
            lookupRateLimiter ?? Mock.Of<IWordLookupRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())),
            addRateLimiter ?? Mock.Of<IWordAddRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())),
            Clock);
    }

    /// <summary>Adds a word with one explanation; returns the explanation.</summary>
    public WordExplanation AddWord(string text)
    {
        var wordId = Db.Insertable(new WordCollection { WordText = text, QueryCount = 1, CreatedAt = 1, UpdatedAt = 1 })
            .ExecuteReturnBigIdentity();
        return AddExplanation(wordId, text, "old:model");
    }

    public WordExplanation AddExplanation(long wordId, string text, string model)
    {
        var explanation = new WordExplanation
        {
            WordCollectionId = wordId, WordText = text, LearningLanguage = "en", ExplanationLanguage = "zh",
            MarkdownExplanation = "stale", AnnotatedMarkdownExplanation = $"The [[target:{text}]] word.",
            Pronunciation = "/x/", ProviderModelName = model, CreatedAt = 1
        };
        explanation.Id = Db.Insertable(explanation).ExecuteReturnBigIdentity();
        return explanation;
    }

    /// <summary>Adds a new word to the user's list; returns its explanation ID.</summary>
    public long AddUserWord(
        int userId, string text, int due, int level = 0, int seen = 0, int? graded = null, long createdAt = 100)
    {
        var explanation = AddWord(text);
        Db.Insertable(new UserWord
        {
            UserId = userId, WordCollectionId = explanation.WordCollectionId, WordExplanationId = explanation.Id,
            Status = Enums.FamiliarityLevel.SomewhatFamiliar, CreatedAt = createdAt, UpdatedAt = createdAt + 1,
            ReviewLevel = level, SeenCount = seen, NextDueDate = due, LastGradedDate = graded
        }).ExecuteCommand();
        return explanation.Id;
    }

    public UserWord UserWord(int userId, long explanationId) =>
        Db.Queryable<UserWord>().Single(uw => uw.UserId == userId && uw.WordExplanationId == explanationId);
}
