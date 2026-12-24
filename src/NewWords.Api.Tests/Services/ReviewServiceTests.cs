using FluentAssertions;
using LLM.Models;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Enums;
using NewWords.Api.Exceptions;
using Xunit;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// The review loop on real repositories. The clock starts at 2026-12-25 10:00 UTC.
/// </summary>
public sealed class ReviewServiceTests : IDisposable
{
    private const int Today = 20261225;
    private readonly ReviewTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(0, "got_it", 1, 20261228)]
    [InlineData(1, "got_it", 2, 20270101)]
    [InlineData(2, "got_it", 3, 20270108)]
    [InlineData(3, "got_it", 4, 20270124)]
    [InlineData(4, "got_it", 5, 20270325)]
    [InlineData(5, "got_it", 5, 20270325)]
    [InlineData(0, "again", 0, 20261226)]
    [InlineData(1, "again", 0, 20261226)]
    [InlineData(2, "again", 0, 20261226)]
    [InlineData(3, "again", 1, 20261226)]
    [InlineData(4, "again", 2, 20261226)]
    [InlineData(5, "again", 3, 20261226)]
    public async Task Grade_MovesTheWordOnTheLadder(int level, string grade, int newLevel, int nextDue)
    {
        var id = _database.AddUserWord(1, "apple", Today, level, seen: 7, graded: 20261201);
        var other = _database.AddUserWord(1, "pear", Today, level);

        var state = await _database.CreateReviewService().GradeAsync(1, id, grade, "UTC");

        state.Should().BeEquivalentTo(new
        {
            WordExplanationId = id, ReviewLevel = newLevel, SeenCount = 8, NextDueDate = nextDue, LastGradedDate = Today
        });
        var row = _database.UserWord(1, id);
        row.Should().BeEquivalentTo(new { ReviewLevel = newLevel, SeenCount = 8, NextDueDate = nextDue, LastGradedDate = Today });
        row.Should().BeEquivalentTo(
            new { Status = FamiliarityLevel.SomewhatFamiliar, CreatedAt = 100L, UpdatedAt = 101L }, "a grade writes only review columns");
        _database.UserWord(1, other).Should().BeEquivalentTo(new { ReviewLevel = level, SeenCount = 0, NextDueDate = Today });
    }

    [Fact]
    public async Task SecondGradeOnTheSameDay_ChangesNothing()
    {
        var id = _database.AddUserWord(1, "apple", Today, level: 2);
        var service = _database.CreateReviewService();

        var first = await service.GradeAsync(1, id, "got_it", "UTC");
        _database.Clock.Advance(TimeSpan.FromHours(13));
        var second = await service.GradeAsync(1, id, "again", "UTC");

        second.Should().BeEquivalentTo(first);
        _database.UserWord(1, id).SeenCount.Should().Be(1);
        (await service.GetDueAsync(1, "UTC")).GradedTodayCount.Should().Be(1);
    }

    [Fact]
    public async Task GradesThatBothReadBeforeEitherWrites_CountOnce()
    {
        var id = _database.AddUserWord(1, "apple", Today, level: 2);
        using var firstDb = _database.Connect();
        using var secondDb = _database.Connect();
        // The first request has read the word and is about to write when the second runs to completion.
        var interleaved = BeforeFirstUserWordUpdate(firstDb, () =>
            _database.CreateReviewService(secondDb).GradeAsync(1, id, "got_it", "UTC").GetAwaiter().GetResult());

        var state = await _database.CreateReviewService(firstDb).GradeAsync(1, id, "again", "UTC");

        interleaved().Should().BeTrue();
        state.Should().BeEquivalentTo(new { ReviewLevel = 3, SeenCount = 1, NextDueDate = 20270108 });
    }

    [Fact]
    public async Task ParallelGrades_CountOnce()
    {
        var id = _database.AddUserWord(1, "apple", Today);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            using var db = _database.Connect();
            await _database.CreateReviewService(db).GradeAsync(1, id, "got_it", "UTC");
        })));

        _database.UserWord(1, id).Should().BeEquivalentTo(new { ReviewLevel = 1, SeenCount = 1, NextDueDate = 20261228 });
    }

    [Fact]
    public async Task Today_IsTheUsersLocalDate()
    {
        // 10:00 UTC on the 25th is 00:00 on the 26th at +14 and 23:00 on the 24th at -11.
        var east = _database.AddUserWord(1, "apple", 20261226);
        var west = _database.AddUserWord(2, "pear", Today);
        var service = _database.CreateReviewService();

        (await service.GetDueAsync(1, "Pacific/Kiritimati")).DueTodayCount.Should().Be(1);
        (await service.GetDueAsync(1, "UTC")).DueTodayCount.Should().Be(0);
        (await service.GetDueAsync(2, "Pacific/Pago_Pago")).DueTodayCount.Should().Be(0);

        (await service.GradeAsync(1, east, "got_it", "Pacific/Kiritimati"))
            .Should().BeEquivalentTo(new { LastGradedDate = 20261226, NextDueDate = 20261229 });
        (await service.GradeAsync(2, west, "again", "Pacific/Pago_Pago"))
            .Should().BeEquivalentTo(new { LastGradedDate = 20261224, NextDueDate = Today });

        // Pago Pago passes midnight an hour later: a new day, so the word can be graded again.
        _database.Clock.Advance(TimeSpan.FromHours(1));
        (await service.GradeAsync(2, west, "got_it", "Pacific/Pago_Pago"))
            .Should().BeEquivalentTo(new { LastGradedDate = Today, SeenCount = 2 });
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(3, 0, 3)]
    [InlineData(25, 0, 20)]
    [InlineData(25, 18, 2)]
    [InlineData(1, 18, 1)]
    [InlineData(25, 20, 0)]
    [InlineData(25, 23, 0)]
    public async Task DueCount_IsLimitedToWhatIsLeftOfTheDailyCap(int due, int graded, int expected)
    {
        for (var i = 0; i < due; i++) _database.AddUserWord(1, $"due{i}", Today - 1);
        for (var i = 0; i < graded; i++) _database.AddUserWord(1, $"graded{i}", 20261230, graded: Today);
        _database.AddUserWord(1, "graded-yesterday", 20261230, graded: Today - 1);
        _database.AddUserWord(2, "someone-else", Today - 1, graded: Today);

        var result = await _database.CreateReviewService().GetDueAsync(1, "UTC");

        result.DueTodayCount.Should().Be(expected);
        result.Items.Should().HaveCount(expected);
        result.GradedTodayCount.Should().Be(graded);
        result.DailyCap.Should().Be(20);
    }

    [Fact]
    public async Task Queue_IsLongestOverdueFirst_ThenOldestRow()
    {
        _database.AddUserWord(1, "today", Today);
        _database.AddUserWord(1, "tie-first", 20261220);
        _database.AddUserWord(1, "tie-second", 20261220);
        _database.AddUserWord(1, "last-year", 20251231, level: 4, seen: 6, graded: 20251001);
        _database.AddUserWord(1, "tomorrow", 20261226);

        var result = await _database.CreateReviewService().GetDueAsync(1, "UTC");

        result.Items.Select(w => w.WordText).Should().Equal("last-year", "tie-first", "tie-second", "today");
        result.Items[0].Should().BeEquivalentTo(new
        {
            ReviewLevel = 4, SeenCount = 6, NextDueDate = 20251231, LastGradedDate = 20251001,
            MarkdownExplanation = "The last-year word.", CreatedAt = 100L, UpdatedAt = 101L
        });
        result.Items[0].SpeechRanges.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null, 20261226)]
    [InlineData("", 20261226)]
    [InlineData("Pacific/Kiritimati", 20261227)]
    [InlineData("Pacific/Pago_Pago", 20261225)]
    public async Task NewWord_StartsAtLevelZero_DueTomorrowOnTheUsersCalendar(string? timezone, int nextDue)
    {
        var explanation = _database.AddWord("apple");

        var added = await _database.CreateVocabularyService().AddUserWordAsync(1, "apple", "en", "zh", timezone);

        var expected = new { ReviewLevel = 0, SeenCount = 0, NextDueDate = nextDue, LastGradedDate = (int?)null };
        added.Should().BeEquivalentTo(expected);
        _database.UserWord(1, explanation.Id).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task InvalidTimezone_FailsAddBeforeAnyWork_ButLookupHasNoSuchCheck()
    {
        _database.LanguageService
            .Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
            .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**", ModelName = "fake:model" });

        var act = () => _database.CreateVocabularyService().AddUserWordAsync(1, "apple", "en", "zh", "Mars/Olympus");

        await act.Should().ThrowAsync<BusinessException>().WithMessage("*Mars/Olympus*");
        _database.LanguageService.VerifyNoOtherCalls();
        _database.Db.Queryable<WordCollection>().Count().Should().Be(0);
    }

    [Fact]
    public async Task ReAdd_KeepsReviewState_EvenWhenAGradeLandsMidway()
    {
        var id = _database.AddUserWord(1, "apple", Today, level: 3, seen: 5);
        var interleaved = GradeBeforeFirstUserWordUpdate(id);

        await _database.CreateVocabularyService().AddUserWordAsync(1, "apple", "en", "zh");

        interleaved().Should().BeTrue();
        var row = _database.UserWord(1, id);
        row.Should().BeEquivalentTo(new { ReviewLevel = 4, SeenCount = 6, NextDueDate = 20270124, LastGradedDate = Today });
        row.UpdatedAt.Should().BeGreaterThan(101);
        _database.Db.Queryable<UserWord>().Count().Should().Be(1);
    }

    [Fact]
    public async Task SwitchExplanation_KeepsReviewState_EvenWhenAGradeLandsMidway()
    {
        var id = _database.AddUserWord(1, "apple", Today, level: 3, seen: 5);
        var wordId = _database.UserWord(1, id).WordCollectionId;
        var replacement = _database.AddExplanation(wordId, "apple", "new:model").Id;
        var interleaved = GradeBeforeFirstUserWordUpdate(id);

        await _database.CreateVocabularyService().SwitchUserDefaultExplanationAsync(1, wordId, replacement);

        interleaved().Should().BeTrue();
        _database.UserWord(1, replacement).Should().BeEquivalentTo(
            new { ReviewLevel = 4, SeenCount = 6, NextDueDate = 20270124, LastGradedDate = Today });
        _database.Db.Queryable<UserWord>().Count().Should().Be(1);
    }

    private Func<bool> GradeBeforeFirstUserWordUpdate(long explanationId) =>
        BeforeFirstUserWordUpdate(_database.Db, () =>
        {
            using var db = _database.Connect();
            _database.CreateReviewService(db).GradeAsync(1, explanationId, "got_it", "UTC").GetAwaiter().GetResult();
        });

    /// <summary>Runs the action between a request's read and its write. The result tells whether it ran.</summary>
    private static Func<bool> BeforeFirstUserWordUpdate(SqlSugar.SqlSugarClient db, Action action)
    {
        var ran = false;
        db.Aop.OnLogExecuting = (sql, _) =>
        {
            if (ran || !sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) || !sql.Contains("UserWords")) return;
            ran = true;
            action();
        };
        return () => ran;
    }
}
