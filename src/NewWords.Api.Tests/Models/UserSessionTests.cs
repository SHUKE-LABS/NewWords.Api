using System.Text.Json;
using FluentAssertions;
using NewWords.Api.Models;
using Xunit;

namespace NewWords.Api.Tests.Models;

public class UserSessionTests
{
    [Fact]
    public void Serialization_UsesLanguageSetupCompletedJsonName()
    {
        var session = new UserSession { LanguageSetupCompleted = true };

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(session));

        document.RootElement.GetProperty("languageSetupCompleted").GetBoolean().Should().BeTrue();
    }
}
