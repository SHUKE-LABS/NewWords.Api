using Api.Framework;
using FluentAssertions;
using LLM;
using LLM.Models;
using LLM.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Services;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

public sealed class ExplanationRewriteBackgroundServiceTests : IDisposable
{
    private const string FirstModel = "openai:first";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cutoff = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    private static readonly long Old = Cutoff.AddDays(-30).ToUnixTimeSeconds();
    private static readonly long Recent = Cutoff.AddDays(1).ToUnixTimeSeconds();

    private readonly SqlSugarClient _db = CreateDatabase();
    private readonly FakeClock _clock = new(Now);
    private readonly CapturingLogger _logger = new();
    private readonly Mock<ILanguageService> _languageService = new(MockBehavior.Strict);
    private readonly List<string> _calls = [];
    private Func<string, Task<ExplanationResult>> _answer = word => Task.FromResult(Success(word));

    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExplanationRewrite:Enabled"] = "true",
            ["ExplanationRewrite:CutoffUtc"] = "2026-12-20T00:00:00Z",
            ["ExplanationRewrite:MaxParallel"] = "1",
            ["ExplanationRewrite:MaxPerDay"] = "100",
            ["Agents:0:Provider"] = "openrouter",
            ["Agents:0:Models:0"] = "fallback",
            ["Agents:1:Provider"] = "openai",
            ["Agents:1:Models:0"] = "first",
            ["Explanation:PreferredModels:0"] = "first",
            ["SupportedLanguages:0:Code"] = "en",
            ["SupportedLanguages:0:Name"] = "English",
            ["SupportedLanguages:1:Code"] = "zh-CN",
            ["SupportedLanguages:1:Name"] = "Chinese (Simplified)",
            ["SupportedLanguages:2:Code"] = "de",
            ["SupportedLanguages:2:Name"] = "German"
        })
        .Build();

    public ExplanationRewriteBackgroundServiceTests()
    {
        // Strict mock: a call to any method with fallback fails the test.
        _languageService
            .Setup(service => service.GetMarkdownExplanationResultAsync(
                It.Is<Agent>(agent => agent.Provider == "openai" && agent.ModelName == "first"),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((Agent _, string word, string _, string _) =>
            {
                lock (_calls)
                {
                    _calls.Add(word);
                }

                return _answer(word);
            });
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ShippedSettings_MakeNoCallAndNoWrite()
    {
        AddPair(1, "old", Old);
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(FindAppSettings())
            .Build();

        shipped["ExplanationRewrite:Enabled"].Should().Be("False");
        (await CreateService(shipped).RunRoundAsync()).Should().BeFalse();

        _calls.Should().BeEmpty();
        RowCount().Should().Be(1);
    }

    [Fact]
    public async Task RewritesOnlyPairsWithNoExplanationSinceTheCutoff()
    {
        AddPair(1, "old", Old);
        AddPair(2, "new", Recent);
        AddPair(3, "mixed", Old);
        AddExplanation(3, "mixed", Recent, "other:model");
        AddUserWord(1, 1);
        var before = Rows();
        var userWordsBefore = _db.Queryable<UserWord>().ToList();

        await RunUntilIdleAsync(CreateService());

        _calls.Should().Equal("old");
        Rows().Take(before.Count).Should().BeEquivalentTo(before);
        _db.Queryable<UserWord>().ToList().Should().BeEquivalentTo(userWordsBefore);
        var added = Rows().Skip(before.Count).Should().ContainSingle().Subject;
        added.WordCollectionId.Should().Be(1);
        added.WordText.Should().Be("old");
        added.LearningLanguage.Should().Be("en");
        added.ExplanationLanguage.Should().Be("zh-CN");
        added.MarkdownExplanation.Should().Be("**old**\nrewritten");
        added.AnnotatedMarkdownExplanation.Should().Be("**[[target:old]]**\nrewritten");
        added.ProviderModelName.Should().Be(FirstModel);
        added.CreatedAt.Should().Be(Now.ToUnixTimeSeconds());

        // Neither this instance nor a restarted one has anything left to do.
        await RunUntilIdleAsync(CreateService());
        _calls.Should().HaveCount(1);
    }

    [Fact]
    public async Task PairWithSeveralRowsAndUsers_IsRewrittenOnce_PerLanguagePair()
    {
        _configuration["ExplanationRewrite:MaxParallel"] = "10";
        var first = AddPair(1, "word", Old);
        var second = AddExplanation(1, "word", Old, "another:model");
        AddUserWord(1, first);
        AddUserWord(2, first);
        AddUserWord(3, second);
        AddExplanation(1, "word", Old, "weak:model", learningLanguage: "de");

        await RunUntilIdleAsync(CreateService());

        _calls.Should().HaveCount(2);
        Rows().Where(row => row.ProviderModelName == FirstModel)
            .Select(row => row.LearningLanguage).Should().BeEquivalentTo("en", "de");
    }

    [Fact]
    public async Task PairAlreadyExplainedByTheCurrentModel_IsNotPaidForAgain()
    {
        AddPair(1, "word", Old, FirstModel);

        // The production index would reject the new row.
        var insert = () => AddExplanation(1, "word", Recent, FirstModel);
        insert.Should().Throw<Exception>().WithMessage("*UNIQUE*");

        await RunUntilIdleAsync(CreateService());

        _calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("1")]
    [InlineData("10")]
    public async Task ListedWordsComeFirst_ThenTheMostQueried(string maxParallel)
    {
        _configuration["ExplanationRewrite:MaxParallel"] = maxParallel;
        AddPair(1, "rare", Old, queryCount: 1);
        AddPair(2, "popular", Old, queryCount: 50);
        AddUserWord(1, AddPair(3, "listed-rare", Old, queryCount: 2));
        AddUserWord(1, AddPair(4, "listed-popular", Old, queryCount: 9));

        await RunUntilIdleAsync(CreateService());

        _calls.Should().Equal("listed-popular", "listed-rare", "popular", "rare");
    }

    [Theory]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(403)]
    [InlineData(429)]
    public async Task RefusalByTheProvider_PausesTenMinutes_ThenRetriesTheSameWord(int status)
    {
        AddPair(1, "first", Old, queryCount: 2);
        AddPair(2, "second", Old, queryCount: 1);
        _answer = _ => Task.FromResult(new ExplanationResult { HttpStatusCode = status, ErrorMessage = "refused" });
        var service = CreateService();

        await RunUntilIdleAsync(service);
        _clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        await RunUntilIdleAsync(service);
        _calls.Should().Equal("first");

        _answer = word => Task.FromResult(Success(word));
        _clock.Advance(TimeSpan.FromSeconds(1));
        await RunUntilIdleAsync(service);

        _calls.Should().Equal("first", "first", "second");
    }

    [Fact]
    public async Task InvalidAnswer_IsLoggedAndSkippedUntilRestart()
    {
        AddPair(1, "bad", Old, queryCount: 3);
        AddPair(2, "throws", Old, queryCount: 2);
        AddPair(3, "good", Old, queryCount: 1);
        _answer = word => word switch
        {
            "bad" => Task.FromResult(new ExplanationResult { ErrorMessage = "invalid structured JSON" }),
            "throws" => throw new InvalidOperationException("broken"),
            _ => Task.FromResult(Success(word))
        };

        var service = CreateService();
        await RunUntilIdleAsync(service);
        await RunUntilIdleAsync(service);

        _calls.Should().Equal("bad", "throws", "good");
        _logger.Messages.Should().Contain(message => message.Contains("'bad'") && message.Contains("invalid structured JSON"));

        await RunUntilIdleAsync(CreateService());
        _calls.Should().Equal("bad", "throws", "good", "bad", "throws");
    }

    [Fact]
    public async Task SkippedPair_StaysSkipped_WhenItGetsAnotherRow()
    {
        // With a cut-off in the future, a row from another model leaves the pair eligible.
        _configuration["ExplanationRewrite:CutoffUtc"] = "2027-01-01T00:00:00Z";
        AddPair(1, "bad", Old);
        AddExplanation(1, "bad", Old, "weak:model", learningLanguage: "de");
        _answer = _ => Task.FromResult(new ExplanationResult { ErrorMessage = "invalid" });
        var service = CreateService();
        await RunUntilIdleAsync(service);
        _calls.Should().HaveCount(2, "each language pair is tried once");

        AddExplanation(1, "bad", Now.ToUnixTimeSeconds(), "another:model");
        await RunUntilIdleAsync(service);

        _calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task FiveFailuresInARow_Pause()
    {
        for (var id = 1; id <= 7; id++)
        {
            AddPair(id, $"word{id}", Old);
        }

        _answer = _ => Task.FromResult(new ExplanationResult { HttpStatusCode = 503, ErrorMessage = "down" });
        var service = CreateService();

        await RunUntilIdleAsync(service);
        _calls.Should().HaveCount(5);

        _clock.Advance(TimeSpan.FromMinutes(10));
        await RunUntilIdleAsync(service);
        _calls.Should().HaveCount(7).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task NeverExceedsTheConfiguredParallelRequests()
    {
        _configuration["ExplanationRewrite:MaxParallel"] = "3";
        for (var id = 1; id <= 7; id++)
        {
            AddPair(id, $"word{id}", Old);
        }

        var running = 0;
        var peak = 0;
        var release = new TaskCompletionSource();
        _answer = async word =>
        {
            peak = Math.Max(peak, ++running);
            await release.Task;
            Interlocked.Decrement(ref running);
            return Success(word);
        };

        // All requests of a round start before the first one can finish.
        var service = CreateService();
        var round = service.RunRoundAsync();
        await WaitUntilAsync(() => running == 3);
        _calls.Should().HaveCount(3);
        release.SetResult();
        await round;
        await RunUntilIdleAsync(service);

        peak.Should().Be(3);
        _calls.Should().HaveCount(7);
    }

    [Fact]
    public async Task DailyMaximum_HoldsAcrossARestartAndFailures_AndResetsAtMidnightUtc()
    {
        _configuration["ExplanationRewrite:MaxParallel"] = "2";
        _configuration["ExplanationRewrite:MaxPerDay"] = "3";
        for (var id = 1; id <= 9; id++)
        {
            AddPair(id, $"word{id}", Old, queryCount: 10 - id);
        }

        // A first explanation created today by a lookup is not a rewrite.
        AddPair(20, "looked-up", Now.ToUnixTimeSeconds());
        _answer = word => Task.FromResult(word == "word1"
            ? new ExplanationResult { ErrorMessage = "invalid" }
            : Success(word));

        await CreateService().RunRoundAsync();
        Rewritten().Should().Be(1);
        await RunUntilIdleAsync(CreateService());
        Rewritten().Should().Be(3);
        await RunUntilIdleAsync(CreateService());
        Rewritten().Should().Be(3);

        _clock.Advance(TimeSpan.FromHours(14));
        await RunUntilIdleAsync(CreateService());
        Rewritten().Should().Be(6);
    }

    [Fact]
    public async Task ReportsOnceAnHour()
    {
        _configuration["ExplanationRewrite:MaxPerDay"] = "1";
        AddPair(1, "bad", Old, queryCount: 3);
        AddPair(2, "good", Old, queryCount: 2);
        AddPair(3, "waiting", Old, queryCount: 1);
        _answer = word => Task.FromResult(word == "bad"
            ? new ExplanationResult { ErrorMessage = "invalid" }
            : Success(word));
        var service = CreateService();

        await RunUntilIdleAsync(service);
        _clock.Advance(TimeSpan.FromMinutes(59));
        await RunUntilIdleAsync(service);
        Reports().Should().Equal("Explanation rewrite: done today 0, failed today 0, remaining 3");

        _clock.Advance(TimeSpan.FromMinutes(1));
        await RunUntilIdleAsync(service);
        Reports().Should().HaveCount(2);
        Reports()[1].Should().Be("Explanation rewrite: done today 1, failed today 1, remaining 2");
    }

    [Theory]
    [InlineData("CutoffUtc", "")]
    [InlineData("MaxParallel", "0")]
    [InlineData("MaxPerDay", "-1")]
    public async Task UnusableSetting_MakesNoCallAndWarnsOnce(string key, string value)
    {
        _configuration[$"ExplanationRewrite:{key}"] = value;
        AddPair(1, "old", Old);
        var service = CreateService();

        (await service.RunRoundAsync()).Should().BeFalse();
        (await service.RunRoundAsync()).Should().BeFalse();

        _calls.Should().BeEmpty();
        _logger.Messages.Should().ContainSingle().Which.Should().Contain("enabled but idle");
    }

    [Fact]
    public async Task EnablingWhileRunning_StartsWork()
    {
        _configuration["ExplanationRewrite:Enabled"] = "false";
        AddPair(1, "old", Old);
        using var service = CreateService();

        await service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _clock.TimersCreated >= 3);
        _calls.Should().BeEmpty();

        _configuration["ExplanationRewrite:Enabled"] = "true";
        var timers = _clock.TimersCreated;
        await WaitUntilAsync(() => _calls.Count == 1 && _clock.TimersCreated > timers + 1);
        await service.StopAsync(CancellationToken.None);

        Rewritten().Should().Be(1);
    }

    private ExplanationRewriteBackgroundService CreateService(IConfiguration? configuration = null) => new(
        _db,
        _languageService.Object,
        new ConfigurationService(configuration ?? _configuration),
        new RepositoryBase<WordExplanation>(_db),
        configuration ?? _configuration,
        _clock,
        _logger);

    private static async Task RunUntilIdleAsync(ExplanationRewriteBackgroundService service)
    {
        for (var round = 0; await service.RunRoundAsync(); round++)
        {
            round.Should().BeLessThan(50, "the service must become idle");
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(5, timeout.Token);
        }
    }

    private static ExplanationResult Success(string word) => new()
    {
        IsSuccess = true,
        ModelName = FirstModel,
        Markdown = $"**{word}**\nrewritten",
        AnnotatedMarkdown = $"**[[target:{word}]]**\nrewritten"
    };

    private static string FindAppSettings()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NewWords.Api.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "src", "NewWords.Api", "appsettings.json");
    }

    private List<WordExplanation> Rows() => _db.Queryable<WordExplanation>().OrderBy(row => row.Id).ToList();

    private int RowCount() => _db.Queryable<WordExplanation>().Count();

    private int Rewritten() => Rows().Count(row => row.ProviderModelName == FirstModel);

    private List<string> Reports() => _logger.Messages.Where(message => message.Contains("done today")).ToList();

    private long AddPair(long wordId, string word, long createdAt, string model = "weak:model", long queryCount = 0)
    {
        _db.Ado.ExecuteCommand(
            "INSERT INTO WordCollection (Id, WordText, QueryCount, CreatedAt) VALUES (@id, @word, @count, 1)",
            new { id = wordId, word, count = queryCount });
        return AddExplanation(wordId, word, createdAt, model);
    }

    private long AddExplanation(
        long wordId, string word, long createdAt, string model, string learningLanguage = "en") =>
        _db.Insertable(new WordExplanation
        {
            WordCollectionId = wordId,
            WordText = word,
            LearningLanguage = learningLanguage,
            ExplanationLanguage = "zh-CN",
            MarkdownExplanation = "old text",
            CreatedAt = createdAt,
            ProviderModelName = model
        }).ExecuteReturnBigIdentity();

    private void AddUserWord(int userId, long explanationId)
    {
        var wordId = _db.Queryable<WordExplanation>().Where(row => row.Id == explanationId)
            .Select(row => row.WordCollectionId).First();
        _db.Insertable(new UserWord
        {
            UserId = userId, WordCollectionId = wordId, WordExplanationId = explanationId, CreatedAt = 1, UpdatedAt = 1
        }).ExecuteCommand();
    }

    private static SqlSugarClient CreateDatabase()
    {
        var db = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = false,
            InitKeyType = InitKeyType.Attribute
        });
        // The unique index is the one from migration 07.
        db.Ado.ExecuteCommand("""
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
            CREATE UNIQUE INDEX UQ_WordExplanations_Collection_Languages_Provider
                ON WordExplanations (WordCollectionId, LearningLanguage, ExplanationLanguage, ProviderModelName);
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

    /// <summary>A settable clock whose timers fire almost at once.</summary>
    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        private int _timersCreated;

        public int TimersCreated => Volatile.Read(ref _timersCreated);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _timersCreated);
            return base.CreateTimer(callback, state, TimeSpan.FromMilliseconds(5), period);
        }
    }

    private sealed class CapturingLogger : ILogger<ExplanationRewriteBackgroundService>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
