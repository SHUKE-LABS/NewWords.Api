using FluentAssertions;
using Flurl.Http.Testing;
using LLM;
using LLM.Models;
using LLM.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class LanguageServiceTests
{
    private static LanguageService CreateLanguageService(params Agent[] agents)
    {
        var configurationService = new Mock<IConfigurationService>();
        configurationService.SetupGet(configuration => configuration.Agents).Returns(agents.ToList());
        configurationService.SetupGet(configuration => configuration.PreferredExplanationModels)
            .Returns(Array.Empty<string>());

        return new LanguageService(
            configurationService.Object,
            new Mock<ILogger<LanguageService>>().Object);
    }

    private static Agent CreateAgent(string modelName)
    {
        return new Agent
        {
            Provider = "FixtureProvider",
            BaseUrl = "https://provider.test/v1",
            ApiKey = "fixture-key",
            ModelName = modelName
        };
    }

    private static object Completion(string content)
    {
        return new
        {
            choices = new[]
            {
                new
                {
                    message = new { content }
                }
            }
        };
    }

    [Fact]
    public void SelectExplanationAgents_KeepsPreferredOpenRouterModelsInOrder()
    {
        var agents = new[]
        {
            new Agent { Provider = "OpenRouter", ModelName = "openai/gpt-5.6-luna" },
            new Agent { Provider = "OpenAI", ModelName = "gpt-4.1-mini" },
            new Agent { Provider = "OpenRouter", ModelName = "google/gemma-4-26b-a4b-it" },
            new Agent { Provider = "OpenRouter", ModelName = "mistralai/devstral-2512:free" }
        };
        var preferredModels = new[]
        {
            "openai/gpt-5.6-luna",
            "google/gemma-4-26b-a4b-it"
        };

        var result = LanguageService.SelectExplanationAgents(agents, preferredModels);

        result.Select(agent => $"{agent.Provider}:{agent.ModelName}")
            .Should()
            .Equal(
                "OpenRouter:openai/gpt-5.6-luna",
                "OpenRouter:google/gemma-4-26b-a4b-it",
                "OpenAI:gpt-4.1-mini",
                "OpenRouter:mistralai/devstral-2512:free");
    }

    [Fact]
    public void SelectExplanationAgents_FallsBackToAllConfiguredAgents_WhenPreferredModelsAreMissing()
    {
        var agents = new[]
        {
            new Agent { Provider = "OpenRouter", ModelName = "mistralai/devstral-2512:free" },
            new Agent { Provider = "OpenAI", ModelName = "gpt-4.1-mini" }
        };
        var preferredModels = new[]
        {
            "openai/gpt-5.6-luna",
            "google/gemma-4-26b-a4b-it"
        };

        var result = LanguageService.SelectExplanationAgents(agents, preferredModels);

        result.Select(agent => $"{agent.Provider}:{agent.ModelName}")
            .Should()
            .Equal(
                "OpenRouter:mistralai/devstral-2512:free",
                "OpenAI:gpt-4.1-mini");
    }

    [Fact]
    public void BuildExplanationSystemPrompt_PreservesCriticalRulesForExamplesAndRelatedWords()
    {
        var prompt = LanguageService.BuildExplanationSystemPrompt("Chinese (Simplified)", "English");

        prompt.Should().Contain("Write the whole response in Chinese (Simplified) except for English words, phrases, IPA, and example sentences.");
        prompt.Should().Contain("The first non-empty line must be only the canonical word or phrase in bold");
        prompt.Should().Contain("[[target:apple]]");
        prompt.Should().Contain("Wrap every speakable learning-language word, phrase, or complete sentence");
        prompt.Should().Contain("Do not mark IPA, glosses, translations, or native-language text");
        prompt.Should().Contain("Only silently correct the input when it is clearly a typo");
        prompt.Should().Contain("If the input is a phrase, idiom, or comparison like \"A vs B\"");
        prompt.Should().Contain("Provide 2 to 4 natural English examples");
        prompt.Should().Contain("Include a related words or phrases section with 3 to 5 relevant English items.");
        prompt.Should().Contain("Do not omit the example sentences section or the related words section unless the input makes that impossible.");
        prompt.Should().Contain("Input: ptofess -> first line: **[[target:profess]]**");
        prompt.Length.Should().BeLessThan(2700);
    }

    [Fact]
    public async Task GetMarkdownExplanationWithFallbackAsync_CleansProviderMarkdownAndRetainsPrivateSource()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWithJson(Completion("French [[target:pain]] means bread."));
        var service = CreateLanguageService(agent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync(
            "pain",
            "Chinese",
            "English");

        result.IsSuccess.Should().BeTrue();
        result.Markdown.Should().Be("French pain means bread.");
        result.AnnotatedMarkdown.Should().Be("French [[target:pain]] means bread.");
        result.SpeechRanges.Should().ContainSingle();
        result.SpeechRanges![0].Start.Should().Be(7);
        result.SpeechRanges[0].End.Should().Be(11);
    }

    [Fact]
    public async Task GetMarkdownExplanationWithFallbackAsync_UsesNextProviderAfterUnrecoverableAnnotations()
    {
        using var httpTest = new HttpTest();
        var firstAgent = CreateAgent("fixture-first");
        var secondAgent = CreateAgent("fixture-second");
        httpTest.RespondWithJson(Completion("[[target:]]"));
        httpTest.RespondWithJson(Completion("**[[target:pain]]** means bread."));
        var service = CreateLanguageService(firstAgent, secondAgent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync(
            "pain",
            "Chinese",
            "English");

        result.IsSuccess.Should().BeTrue();
        result.ModelName.Should().Be("FixtureProvider:fixture-second");
        result.Markdown.Should().Be("**pain** means bread.");
        result.AnnotatedMarkdown.Should().Be("**[[target:pain]]** means bread.");
        httpTest.ShouldHaveCalled("https://provider.test/v1/chat/completions").Times(2);
    }

    [Fact]
    public async Task GetMarkdownExplanationAsync_ReturnsCleanMarkdownWithoutAnnotationMarkers()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWithJson(Completion("**[[target:pain]]** means bread."));
        var service = CreateLanguageService(agent);

        var result = await service.GetMarkdownExplanationAsync(
            agent,
            "pain",
            "English",
            "Chinese");

        result.Should().Be("**pain** means bread.");
        result.Should().NotContain("[[target:");
    }
}
