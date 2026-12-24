using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace NewWords.Api.Tests.Migrations;

/// <summary>
/// CI has no MySQL server, so this checks the script's text.
/// </summary>
public class WordCollectionAccentMigrationTests
{
    private static readonly string Migration = ReadMigration();

    [Fact]
    public void Migration_RefreshesStatistics_AfterTheTableRebuildAndBeforeTheFirstJoin()
    {
        var rebuild = Migration.IndexOf("ALTER TABLE WordCollection MODIFY", StringComparison.Ordinal);
        var analyze = Migration.IndexOf(
            "\nANALYZE TABLE WordCollection, WordExplanations, UserWords;", StringComparison.Ordinal);
        var firstJoin = Migration.IndexOf("\nINNER JOIN", StringComparison.Ordinal);

        rebuild.Should().BePositive();
        analyze.Should().BeGreaterThan(rebuild);
        firstJoin.Should().BeGreaterThan(analyze);
    }

    [Fact]
    public void Migration_MovesExplanations_InAFixedJoinOrderFromWordExplanations()
    {
        var joins = Regex.Match(Migration, @"(?ms)^UPDATE WordExplanations.+?(?=^SET )").Value
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Replace(line, " ON .*", ""));

        joins.Should().Equal(
            "UPDATE WordExplanations AS we",
            "STRAIGHT_JOIN WordCollection AS wc",
            "STRAIGHT_JOIN WordCollection AS target",
            "LEFT JOIN UserWords AS uw");
    }

    private static string ReadMigration()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var path = Path.Combine(
                directory.FullName, "migration_scripts", "21_word_collection_accent_sensitive.sql");
            if (File.Exists(path)) return File.ReadAllText(path);
        }

        throw new FileNotFoundException("Could not locate the word collection accent migration.");
    }
}
