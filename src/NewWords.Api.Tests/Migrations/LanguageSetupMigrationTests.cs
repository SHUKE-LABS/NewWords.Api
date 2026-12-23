using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace NewWords.Api.Tests.Migrations;

public class LanguageSetupMigrationTests
{
    [Fact]
    public void Migration_PreservesLegacyLanguageValuesAndDefaultsCompletionToTrue()
    {
        var migration = ReadMigration();

        migration.Should().Contain("INFORMATION_SCHEMA.COLUMNS");
        migration.Should().Contain(
            "ALTER TABLE Users ADD COLUMN LanguageSetupCompleted TINYINT(1) NOT NULL DEFAULT 1");
        migration.Should().Contain("'SELECT 1'");
        Regex.IsMatch(migration, @"(?im)^\s*(UPDATE|DELETE)\s+Users\b").Should().BeFalse();
        Regex.IsMatch(migration, @"(?im)^\s*SET\s+[^\n]*(NativeLanguage|CurrentLearningLanguage)").Should().BeFalse();
    }

    private static string ReadMigration()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var path = Path.Combine(
                directory.FullName,
                "migration_scripts",
                "15_language_setup_completed.sql");
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the language setup migration.");
    }
}
