using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace NewWords.Api.Tests.Migrations;

/// <summary>
/// CI has no MySQL server, so this runs the script's seed statement, unchanged, on SQLite.
/// </summary>
public class UserStoryProgressMigrationTests
{
    private static readonly string SeedStatement = ReadSeedStatement();

    [Fact]
    public void Seed_AddsTheNewestUsedWordPerLanguage_AndChangesNothingWhenRunAgain()
    {
        using var db = CreateDatabase();
        // User 1: German and English words with stories, and a newer unused word in each language.
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddWord(db, userId: 1, wordId: 2, "de", addedAt: 110);
        AddWord(db, userId: 1, wordId: 3, "de", addedAt: 120);
        AddWord(db, userId: 1, wordId: 4, "en", addedAt: 200);
        AddWord(db, userId: 1, wordId: 5, "en", addedAt: 210);
        AddStory(db, userId: 1, "de", createdAt: 150, 1, 2);
        AddStory(db, userId: 1, "en", createdAt: 300, 4);
        // Custom-word stories have no StoryWords rows.
        AddStory(db, userId: 1, "de", createdAt: 400);
        // User 2 has only a custom-word story. User 1's stories must not count for them.
        AddWord(db, userId: 2, wordId: 1, "de", addedAt: 100);
        AddStory(db, userId: 2, "de", createdAt: 400);

        Seed(db).Should().Be(2);
        ReadProgress(db).Should().Equal("1 de 110", "1 en 200");

        Seed(db).Should().Be(0);
        ReadProgress(db).Should().Equal("1 de 110", "1 en 200");
    }

    [Fact]
    public void Seed_KeepsExistingRows()
    {
        using var db = CreateDatabase();
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddStory(db, userId: 1, "de", createdAt: 150, 1);
        Execute(db, "INSERT INTO UserStoryProgress VALUES (1, 'de', 999)");

        Seed(db).Should().Be(0);
        ReadProgress(db).Should().Equal("1 de 999");
    }

    [Fact]
    public void Seed_WordInTwoLanguages_CountsOnlyForTheLanguageOfItsStory()
    {
        using var db = CreateDatabase();
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddWord(db, userId: 1, wordId: 1, "en", addedAt: 120);
        AddStory(db, userId: 1, "de", createdAt: 150, 1);

        Seed(db);

        ReadProgress(db).Should().Equal("1 de 100");
    }

    [Fact]
    public void Seed_StoryInALanguageTheUserDoesNotHaveTheWordIn_CountsForTheLanguageOfTheWord()
    {
        using var db = CreateDatabase();
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddStory(db, userId: 1, "fr", createdAt: 150, 1);

        Seed(db);

        ReadProgress(db).Should().Equal("1 de 100");
    }

    [Fact]
    public void Seed_WordAddedInTheStoryLanguageAfterTheStory_StillCountsForTheLanguageOfTheUsedWord()
    {
        using var db = CreateDatabase();
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddStory(db, userId: 1, "fr", createdAt: 150, 1);
        AddWord(db, userId: 1, wordId: 1, "fr", addedAt: 200);

        Seed(db);

        ReadProgress(db).Should().Equal("1 de 100");
    }

    [Fact]
    public void Seed_WordAddedAgainAfterItsStory_KeepsTheTimeOfTheUsedOne()
    {
        using var db = CreateDatabase();
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 100);
        AddWord(db, userId: 1, wordId: 1, "de", addedAt: 500);
        AddStory(db, userId: 1, "de", createdAt: 150, 1);

        Seed(db);

        ReadProgress(db).Should().Equal("1 de 100");
    }

    private static SqliteConnection CreateDatabase()
    {
        SqliteConnection db = new("Data Source=:memory:");
        db.Open();
        Execute(db, """
            CREATE TABLE Users (Id INTEGER PRIMARY KEY);
            CREATE TABLE WordExplanations (
                Id INTEGER PRIMARY KEY, WordCollectionId INTEGER NOT NULL, LearningLanguage TEXT NOT NULL);
            CREATE TABLE UserWords (
                Id INTEGER PRIMARY KEY, UserId INTEGER NOT NULL, WordExplanationId INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL);
            CREATE TABLE Stories (
                Id INTEGER PRIMARY KEY, UserId INTEGER NOT NULL, LearningLanguage TEXT NOT NULL,
                CreatedAt INTEGER NOT NULL);
            CREATE TABLE StoryWords (
                Id INTEGER PRIMARY KEY, StoryId INTEGER NOT NULL, WordCollectionId INTEGER NOT NULL);
            CREATE TABLE UserStoryProgress (
                UserId INTEGER NOT NULL, LearningLanguage TEXT NOT NULL, LastStoryGenerationAt INTEGER NOT NULL,
                PRIMARY KEY (UserId, LearningLanguage));
            INSERT INTO Users VALUES (1), (2);
            """);
        return db;
    }

    private static void AddWord(SqliteConnection db, int userId, int wordId, string language, long addedAt)
    {
        Execute(db, $"""
            INSERT INTO WordExplanations (WordCollectionId, LearningLanguage) VALUES ({wordId}, '{language}');
            INSERT INTO UserWords (UserId, WordExplanationId, CreatedAt)
            VALUES ({userId}, last_insert_rowid(), {addedAt});
            """);
    }

    private static void AddStory(
        SqliteConnection db, int userId, string language, long createdAt, params int[] wordIds)
    {
        Execute(db, $"""
            INSERT INTO Stories (UserId, LearningLanguage, CreatedAt) VALUES ({userId}, '{language}', {createdAt});
            """);
        foreach (var wordId in wordIds)
        {
            Execute(db, $"INSERT INTO StoryWords (StoryId, WordCollectionId) SELECT MAX(Id), {wordId} FROM Stories");
        }
    }

    private static int Seed(SqliteConnection db) => Execute(db, SeedStatement);

    private static int Execute(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    private static List<string> ReadProgress(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT UserId || ' ' || LearningLanguage || ' ' || LastStoryGenerationAt
            FROM UserStoryProgress ORDER BY UserId, LearningLanguage
            """;
        using var reader = command.ExecuteReader();
        List<string> rows = new();
        while (reader.Read()) rows.Add(reader.GetString(0));
        return rows;
    }

    private static string ReadSeedStatement()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "migration_scripts", "22_user_story_progress.sql");
            if (File.Exists(path))
            {
                return Regex.Matches(File.ReadAllText(path), @"(?ms)^INSERT INTO .+?;").Single().Value;
            }
        }

        throw new FileNotFoundException("Could not locate the user story progress migration.");
    }
}
