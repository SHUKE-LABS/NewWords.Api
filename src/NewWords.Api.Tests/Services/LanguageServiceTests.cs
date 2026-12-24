using System.Text.Json;
using FluentAssertions;
using Flurl.Http;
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
        return CreateLanguageService(new Mock<ILogger<LanguageService>>().Object, agents);
    }

    private static LanguageService CreateLanguageService(
        ILogger<LanguageService> logger,
        params Agent[] agents)
    {
        var configurationService = new Mock<IConfigurationService>();
        configurationService.SetupGet(configuration => configuration.Agents).Returns(agents.ToList());
        configurationService.SetupGet(configuration => configuration.PreferredExplanationModels)
            .Returns(Array.Empty<string>());

        return new LanguageService(
            configurationService.Object,
            logger);
    }

    private static Agent CreateAgent(
        string modelName,
        string provider = "FixtureProvider",
        string baseUrl = "https://provider.test/v1")
    {
        return new Agent
        {
            Provider = provider,
            BaseUrl = baseUrl,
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

    private static object CompletionForOperation(string operation)
    {
        return operation switch
        {
            "detection" => Completion("{\"languageCode\":\"en\",\"confidenceLevel\":0.95}"),
            "story" => Completion("Generated story"),
            "explanation" => Completion("**[[target:pain]]** means bread."),
            _ => throw new ArgumentException($"Unknown operation: {operation}", nameof(operation))
        };
    }

    private static async Task<bool> RunOperationAsync(LanguageService service, string operation)
    {
        return operation switch
        {
            "detection" => (await service.GetDetectedLanguageWithFallbackAsync("hello")).IsSuccessful,
            "story" => (await service.GetStoryWithFallbackAsync("hello", "English", "Chinese")).IsSuccess,
            "explanation" => (await service.GetMarkdownExplanationWithFallbackAsync("pain", "Chinese", "English")).IsSuccess,
            _ => throw new ArgumentException($"Unknown operation: {operation}", nameof(operation))
        };
    }

    private static JsonElement GetRequestBody(FlurlCall call)
    {
        call.RequestBody.Should().NotBeNull();
        using var document = JsonDocument.Parse(call.RequestBody!);
        return document.RootElement.Clone();
    }

    [Fact]
    public void SelectExplanationAgents_KeepsPreferredProviderModelsInOrder()
    {
        var agents = new[]
        {
            new Agent { Provider = "OpenRouter", ModelName = "openai/gpt-6-luna" },
            new Agent { Provider = "OpenAI", ModelName = "gpt-6-luna" },
            new Agent { Provider = "OpenRouter", ModelName = "openai/gpt-5.6-luna" },
            new Agent { Provider = "OpenRouter", ModelName = "mistralai/devstral-2512:free" }
        };
        var preferredModels = new[]
        {
            "gpt-6-luna",
            "openai/gpt-6-luna",
            "openai/gpt-5.6-luna"
        };

        var result = LanguageService.SelectExplanationAgents(agents, preferredModels);

        result.Select(agent => $"{agent.Provider}:{agent.ModelName}")
            .Should()
            .Equal(
                "OpenAI:gpt-6-luna",
                "OpenRouter:openai/gpt-6-luna",
                "OpenRouter:openai/gpt-5.6-luna",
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
            "gpt-6-luna",
            "openai/gpt-6-luna",
            "openai/gpt-5.6-luna"
        };

        var result = LanguageService.SelectExplanationAgents(agents, preferredModels);

        result.Select(agent => $"{agent.Provider}:{agent.ModelName}")
            .Should()
            .Equal(
                "OpenRouter:mistralai/devstral-2512:free",
                "OpenAI:gpt-4.1-mini");
    }

    [Theory]
    [InlineData("openai", "explanation")]
    [InlineData("openai", "story")]
    [InlineData("openai", "detection")]
    [InlineData("OpenRouter", "explanation")]
    [InlineData("OpenRouter", "story")]
    [InlineData("OpenRouter", "detection")]
    public async Task ChatCompletionBody_UsesProviderSpecificFieldsForEachOperation(
        string provider,
        string operation)
    {
        using var httpTest = new HttpTest();
        string modelName = provider.Equals("openai", StringComparison.OrdinalIgnoreCase)
            ? "gpt-6-luna"
            : "openai/gpt-6-luna";
        Agent agent = CreateAgent(modelName, provider);
        httpTest.RespondWithJson(CompletionForOperation(operation));
        LanguageService service = CreateLanguageService(agent);

        bool success = await RunOperationAsync(service, operation);

        success.Should().BeTrue();
        JsonElement body = GetRequestBody(httpTest.CallLog.Single());
        body.GetProperty("model").GetString().Should().Be(modelName);
        body.GetProperty("temperature").GetDouble().Should().BeGreaterThan(0);

        bool isOpenAi = provider.Equals("openai", StringComparison.OrdinalIgnoreCase);
        body.TryGetProperty("reasoning_effort", out JsonElement reasoningEffort).Should().Be(isOpenAi);
        body.TryGetProperty("max_completion_tokens", out JsonElement maxCompletionTokens).Should().Be(isOpenAi);
        body.TryGetProperty("reasoning", out JsonElement reasoning).Should().Be(!isOpenAi);
        body.TryGetProperty("max_tokens", out JsonElement maxTokens).Should().Be(!isOpenAi);

        if (isOpenAi)
        {
            reasoningEffort.GetString().Should().Be("none");
            maxCompletionTokens.GetInt32().Should().BeGreaterThan(0);
        }
        else
        {
            reasoning.GetProperty("effort").GetString().Should().Be("none");
            reasoning.GetProperty("exclude").GetBoolean().Should().BeTrue();
            maxTokens.GetInt32().Should().BeGreaterThan(0);
        }
    }

    [Theory]
    [InlineData("explanation")]
    [InlineData("story")]
    [InlineData("detection")]
    public async Task OpenAiSuccess_DoesNotCallOpenRouterAfterPrimarySuccess(string operation)
    {
        using var httpTest = new HttpTest();
        Agent openAiAgent = CreateAgent("gpt-6-luna", "openai", "https://api.openai.test/v1");
        Agent openRouterAgent = CreateAgent("openai/gpt-6-luna", "openrouter", "https://openrouter.test/v1");
        httpTest.RespondWithJson(CompletionForOperation(operation));
        LanguageService service = CreateLanguageService(openAiAgent, openRouterAgent);

        bool success = await RunOperationAsync(service, operation);

        success.Should().BeTrue();
        httpTest.ShouldHaveCalled("https://api.openai.test/v1/chat/completions").Times(1);
        httpTest.ShouldNotHaveCalled("https://openrouter.test/v1/chat/completions");
    }

    [Theory]
    [InlineData("explanation", 401, "invalid_api_key")]
    [InlineData("story", 401, "invalid_api_key")]
    [InlineData("detection", 401, "invalid_api_key")]
    [InlineData("explanation", 429, "insufficient_quota")]
    [InlineData("story", 429, "insufficient_quota")]
    [InlineData("detection", 429, "insufficient_quota")]
    [InlineData("explanation", 500, "server_error")]
    [InlineData("story", 500, "server_error")]
    [InlineData("detection", 500, "server_error")]
    public async Task Fallback_UsesNextAgentAfterProviderHttpFailure(
        string operation,
        int statusCode,
        string errorCode)
    {
        using var httpTest = new HttpTest();
        RecordingLogger<LanguageService> logger = new();
        Agent openAiAgent = CreateAgent("gpt-6-luna", "openai");
        Agent openRouterAgent = CreateAgent("openai/gpt-6-luna", "openrouter");
        httpTest
            .RespondWithJson(new { error = new { code = errorCode, message = "provider failure" } }, statusCode)
            .RespondWithJson(CompletionForOperation(operation));
        LanguageService service = CreateLanguageService(logger, openAiAgent, openRouterAgent);

        bool success = await RunOperationAsync(service, operation);

        success.Should().BeTrue();
        httpTest.CallLog.Should().HaveCount(2);
        logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("Provider=openai", StringComparison.Ordinal)
            && entry.Message.Contains($"HttpStatus={statusCode}", StringComparison.Ordinal)
            && entry.Message.Contains($"ErrorCode={errorCode}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("explanation")]
    [InlineData("story")]
    [InlineData("detection")]
    public async Task Fallback_UsesNextAgentAfterTimeout(string operation)
    {
        using var httpTest = new HttpTest();
        RecordingLogger<LanguageService> logger = new();
        Agent openAiAgent = CreateAgent("gpt-6-luna", "openai");
        Agent openRouterAgent = CreateAgent("openai/gpt-6-luna", "openrouter");
        httpTest
            .SimulateTimeout()
            .RespondWithJson(CompletionForOperation(operation));
        LanguageService service = CreateLanguageService(logger, openAiAgent, openRouterAgent);

        bool success = await RunOperationAsync(service, operation);

        success.Should().BeTrue();
        httpTest.CallLog.Should().HaveCount(2);
        logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("Provider=openai", StringComparison.Ordinal)
            && entry.Message.Contains("HttpStatus=", StringComparison.Ordinal)
            && entry.Message.Contains("ErrorCode=timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetMarkdownExplanationWithFallbackAsync_UsesLowercaseOpenAiProviderModelName()
    {
        using var httpTest = new HttpTest();
        Agent agent = CreateAgent("gpt-6-luna", "openai");
        httpTest.RespondWithJson(CompletionForOperation("explanation"));
        LanguageService service = CreateLanguageService(agent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync("pain", "Chinese", "English");

        result.IsSuccess.Should().BeTrue();
        result.ModelName.Should().Be("openai:gpt-6-luna");
    }

    [Fact]
    public async Task GetStoryWithFallbackAsync_UsesOpenAiModelName()
    {
        using var httpTest = new HttpTest();
        Agent agent = CreateAgent("gpt-6-luna", "openai");
        httpTest.RespondWithJson(CompletionForOperation("story"));
        LanguageService service = CreateLanguageService(agent);

        var result = await service.GetStoryWithFallbackAsync("hello", "English", "Chinese");

        result.IsSuccess.Should().BeTrue();
        result.ModelName.Should().Be("gpt-6-luna");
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

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            return NoopScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }

        private sealed class NoopScope : IDisposable
        {
            public static NoopScope Instance { get; } = new();

            public void Dispose()
            {
            }
        }
    }
}
