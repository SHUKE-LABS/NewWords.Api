using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace NewWords.Api.Tests.Migrations;

/// <summary>
/// CI has no MySQL server, so this checks the script's text.
/// </summary>
public class UserWordReviewMigrationTests
{
    private static readonly string Migration = ReadMigration();

    [Theory]
    [InlineData("ReviewLevel INT NOT NULL DEFAULT 0")]
    [InlineData("SeenCount INT NOT NULL DEFAULT 0")]
    [InlineData("NextDueDate INT NOT NULL DEFAULT 0")]
    [InlineData("LastGradedDate INT NULL")]
    public void Migration_AddsEachColumnOnlyWhenMissing(string definition)
    {
        var column = definition.Split(' ')[0];

        Regex.IsMatch(
            Migration,
            $@"COLUMN_NAME = '{column}'\) = 0,\s+'ALTER TABLE UserWords ADD COLUMN {Regex.Escape(definition)}',\s+'DO 0'\)")
            .Should().BeTrue();
    }

    [Fact]
    public void Migration_SchedulesUnscheduledWordsNewestFirst_FivePerDayPerUser_FromTheUtcDate()
    {
        Migration.Should().Contain("PARTITION BY UserId ORDER BY CreatedAt DESC, Id DESC");
        Migration.Should().Contain("WHERE NextDueDate = 0");
        Migration.Should().Contain("UTC_DATE() + INTERVAL ((ranked.Position - 1) DIV 5) DAY");
    }

    [Fact]
    public void Migration_WritesOnlyNextDueDate()
    {
        Regex.Matches(Migration, @"(?m)^SET (?!@)(.+?) =").Select(m => m.Groups[1].Value)
            .Should().Equal("word.NextDueDate");
        Regex.IsMatch(Migration, @"(?im)^\s*(DELETE|INSERT|DROP|TRUNCATE)\b").Should().BeFalse();
    }

    private static string ReadMigration()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "migration_scripts", "20_user_word_review.sql");
            if (File.Exists(path)) return File.ReadAllText(path);
        }

        throw new FileNotFoundException("Could not locate the user word review migration.");
    }
}
