using Api.Framework;
using FluentAssertions;
using LLM;
using LLM.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// Looked-up forms that the model corrects, on real repositories and the production unique indexes.
/// </summary>
public sealed class VocabularyServiceLookupFormTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"newwords-lookup-form-{Guid.NewGuid():N}.db");
    private readonly Mock<ILanguageService> _languageService = new();
    private readonly SqlSugarClient _db;

    public VocabularyServiceLookupFormTests()
    {
        _db = CreateDatabase();
        _db.Ado.ExecuteCommand("""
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
                ProviderModelName TEXT NULL,
                UNIQUE (WordCollectionId, LearningLanguage, ExplanationLanguage, ProviderModelName)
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

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_databasePath);
    }

    [Fact]
    public async Task CorrectedForm_IsGeneratedOnce_ForLaterLookupsAndAddsByAnyUser()
    {
        ModelAnswers("applw", "apple");
        var service = CreateService(_db);

        var first = await service.LookupWordAsync(1, "applw", "en", "zh");
        var second = await service.LookupWordAsync(2, " Applw! ", "en", "zh");
        var added = await service.AddUserWordAsync(2, "applw", "en", "zh");

        first.Explanation.WordText.Should().Be("apple");
        second.Explanation.Id.Should().Be(first.Explanation.Id);
        added.Id.Should().Be(first.Explanation.Id);
        VerifyAiCalls(1);
        Words().Should().ContainSingle().Which.WordText.Should().Be("apple");
        Mappings().Should().ContainSingle().Which.Form.Should().Be("applw");
        _db.Queryable<UserWord>().Single().WordExplanationId.Should().Be(first.Explanation.Id);
    }

    [Fact]
    public async Task UncorrectedWord_WritesNoMapping()
    {
        ModelAnswers("apple", "Apple");

        await CreateService(_db).LookupWordAsync(1, "apple", "en", "zh");

        Mappings().Should().BeEmpty();
    }

    [Fact]
    public async Task Mapping_AppliesOnlyToItsLanguagePair()
    {
        ModelAnswers("hat", "haben", learningLanguage: "German");
        ModelAnswers("hat", "hat");
        ModelAnswers("hat", "haben", learningLanguage: "German", explanationLanguage: "Spanish");
        var service = CreateService(_db);

        var german = await service.LookupWordAsync(1, "hat", "de", "zh");
        var english = await service.LookupWordAsync(1, "hat", "en", "zh");
        var germanForSpanish = await service.LookupWordAsync(1, "hat", "de", "es");
        var germanAgain = await service.LookupWordAsync(1, "hat", "de", "zh");

        VerifyAiCalls(3);
        english.Explanation.WordText.Should().Be("hat");
        germanForSpanish.Explanation.ExplanationLanguage.Should().Be("es");
        germanAgain.Explanation.Id.Should().Be(german.Explanation.Id);
        Mappings().Select(m => (m.LearningLanguage, m.ExplanationLanguage))
            .Should().BeEquivalentTo([("de", "zh"), ("de", "es")]);
    }

    [Fact]
    public async Task ConcurrentFirstLookups_BothSucceed_AndLeaveOneMapping()
    {
        // Hold both AI calls until each request has missed locally.
        var bothMissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        _languageService.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("applw", "Chinese", "English"))
            .Returns(async () =>
            {
                if (Interlocked.Increment(ref calls) == 2) bothMissed.SetResult();
                await bothMissed.Task.WaitAsync(TimeSpan.FromSeconds(20));
                return Answer("apple");
            });
        using var firstDb = CreateDatabase();
        using var secondDb = CreateDatabase();

        var results = await Task.WhenAll(
            Task.Run(() => CreateService(firstDb).LookupWordAsync(1, "applw", "en", "zh")),
            Task.Run(() => CreateService(secondDb).LookupWordAsync(2, "applw", "en", "zh")));

        calls.Should().Be(2);
        results[1].Explanation.Id.Should().Be(results[0].Explanation.Id);
        Words().Should().ContainSingle();
        Mappings().Should().ContainSingle();
    }

    [Fact]
    public async Task OwnExplanationOfTheForm_WinsOverTheMapping()
    {
        var form = AddWord("applw");
        var canonical = AddWord("apple");
        var own = AddExplanation(form, "applw");
        AddExplanation(canonical, "apple");
        AddMapping("applw", canonical);

        var result = await CreateService(_db).LookupWordAsync(1, "applw", "en", "zh");

        result.Explanation.Id.Should().Be(own);
        VerifyAiCalls(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MappingToASoftDeletedWord_RegeneratesAndRestoresTheWord(bool formHasLiveRow)
    {
        var canonical = AddWord("apple", deleted: true);
        if (formHasLiveRow) AddWord("applw");
        AddMapping("applw", canonical);
        ModelAnswers("applw", "apple");
        var service = CreateService(_db);

        var result = await service.LookupWordAsync(1, "applw", "en", "zh");
        var again = await service.LookupWordAsync(2, "applw", "en", "zh");

        result.Explanation.WordCollectionId.Should().Be(canonical);
        again.Explanation.Id.Should().Be(result.Explanation.Id);
        VerifyAiCalls(1);
        Words().Should().OnlyContain(w => w.DeletedAt == null);
        Mappings().Should().ContainSingle().Which.WordCollectionId.Should().Be(canonical);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnusableMapping_IsRepairedToTheNewCanonicalWord(bool targetDeleted)
    {
        // The target is soft-deleted, or live without an explanation for this pair.
        var stale = AddWord("apply", targetDeleted);
        AddExplanation(stale, "apply", explanationLanguage: targetDeleted ? "zh" : "es");
        AddMapping("applw", stale);
        ModelAnswers("applw", "apple");
        var service = CreateService(_db);

        var result = await service.LookupWordAsync(1, "applw", "en", "zh");
        await service.LookupWordAsync(1, "applw", "en", "zh");

        result.Explanation.WordText.Should().Be("apple");
        VerifyAiCalls(1);
        Mappings().Should().ContainSingle().Which.WordCollectionId.Should().Be(result.Explanation.WordCollectionId);
    }

    [Fact]
    public async Task FailedAiCall_WritesNoMapping()
    {
        _languageService.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("applw", "Chinese", "English"))
            .ReturnsAsync(new ExplanationResult { IsSuccess = false, ErrorMessage = "down" });

        var act = () => CreateService(_db).LookupWordAsync(1, "applw", "en", "zh");

        await act.Should().ThrowAsync<BusinessException>();
        Mappings().Should().BeEmpty();
        Words().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorrectedForm_LeavesTheSameSpellingInAnotherLanguageUnchanged(bool headwordExists)
    {
        var hat = AddWord("hat");
        var englishHat = AddExplanation(hat, "hat");
        long? haben = headwordExists ? AddWord("haben") : null;
        var before = Words().Single(w => w.Id == hat);
        ModelAnswers("hat", "haben", learningLanguage: "German");
        var service = CreateService(_db);

        var german = await service.LookupWordAsync(1, "hat", "de", "zh");
        var english = await service.LookupWordAsync(2, "hat", "en", "zh");

        var words = Words();
        words.Select(w => w.WordText).Should().BeEquivalentTo("hat", "haben");
        words.Single(w => w.Id == hat).Should().BeEquivalentTo(before);
        german.Explanation.WordCollectionId.Should().Be(haben ?? words.Single(w => w.WordText == "haben").Id);
        english.Explanation.Id.Should().Be(englishHat);
        VerifyAiCalls(1);
    }

    [Fact]
    public async Task EnsureCanonicalWordAsync_RestoresASoftDeletedWord()
    {
        var hat = AddWord("hat", deleted: true);

        (await CreateService(_db).EnsureCanonicalWordAsync("hat")).Should().Be(hat);

        Words().Should().ContainSingle().Which.DeletedAt.Should().BeNull();
    }

    private void ModelAnswers(
        string input, string headword, string learningLanguage = "English", string explanationLanguage = "Chinese") =>
        _languageService.Setup(l => l.GetMarkdownExplanationWithFallbackAsync(input, explanationLanguage, learningLanguage))
            .ReturnsAsync(() => Answer(headword));

    private static ExplanationResult Answer(string headword) =>
        new() { IsSuccess = true, Markdown = $"**{headword}**\nMeaning.", ModelName = "fake:model" };

    private void VerifyAiCalls(int count) => _languageService.Verify(
        l => l.GetMarkdownExplanationWithFallbackAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
        Times.Exactly(count));

    private List<WordCollection> Words() => _db.Queryable<WordCollection>().ToList();

    private List<WordLookupForm> Mappings() => _db.Queryable<WordLookupForm>().ToList();

    private long AddWord(string text, bool deleted = false) => _db.Insertable(new WordCollection
    {
        WordText = text, QueryCount = 1, CreatedAt = 1, UpdatedAt = 1, DeletedAt = deleted ? 2 : null
    }).ExecuteReturnBigIdentity();

    private long AddExplanation(long wordId, string text, string explanationLanguage = "zh") => _db.Insertable(new WordExplanation
    {
        WordCollectionId = wordId, WordText = text, LearningLanguage = "en", ExplanationLanguage = explanationLanguage,
        MarkdownExplanation = $"**{text}**", ProviderModelName = "old:model", CreatedAt = 1
    }).ExecuteReturnBigIdentity();

    private void AddMapping(string form, long wordId) => _db.Insertable(new WordLookupForm
    {
        Form = form, LearningLanguage = "en", ExplanationLanguage = "zh", WordCollectionId = wordId, CreatedAt = 1, UpdatedAt = 1
    }).ExecuteCommand();

    private SqlSugarClient CreateDatabase() => new(new ConnectionConfig
    {
        ConnectionString = $"DataSource={_databasePath};Default Timeout=30",
        DbType = DbType.Sqlite,
        IsAutoCloseConnection = false
    });

    private VocabularyService CreateService(ISqlSugarClient db)
    {
        var configuration = new Mock<IConfigurationService>();
        foreach (var (code, name) in new[] { ("en", "English"), ("de", "German"), ("zh", "Chinese"), ("es", "Spanish") })
        {
            configuration.Setup(c => c.GetLanguageName(code)).Returns(name);
        }

        var entitlement = new Mock<IEntitlementService>();
        entitlement.Setup(e => e.FreeWordCap).Returns(EntitlementConstants.DefaultFreeWordCap);
        var rateLimiter = new Mock<IWordLookupRateLimiter>();
        rateLimiter.Setup(r => r.TryAcquire(It.IsAny<int>())).Returns(true);

        return new VocabularyService(
            db,
            _languageService.Object,
            configuration.Object,
            NullLogger<VocabularyService>.Instance,
            new RepositoryBase<WordCollection>(db),
            new RepositoryBase<WordExplanation>(db),
            new RepositoryBase<WordLookupForm>(db),
            new UserWordRepository(db),
            entitlement.Object,
            rateLimiter.Object,
            Mock.Of<IWordAddRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())),
            TimeProvider.System);
    }
}
