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

    private static object Completion(
        string content,
        string? refusal = null,
        string? finishReason = null)
    {
        return new
        {
            choices = new[]
            {
                new
                {
                    message = new { content, refusal },
                    finish_reason = finishReason
                }
            }
        };
    }

    private static string StructuredExplanationJson(
        string headword = "pain",
        string ipa = "peɪn",
        bool includeCulture = true,
        bool includeRunMarkup = false)
    {
        return JsonSerializer.Serialize(new StructuredExplanationResponse
        {
            Headword = headword,
            Ipa = ipa,
            Headings = new StructuredExplanationHeadings
            {
                Meanings = "Meanings",
                Examples = "Examples",
                Related = "Related",
                Culture = "Culture"
            },
            Meanings =
            [
                new StructuredExplanationMeaning
                {
                    Title = "Core sense",
                    Explanation =
                    [
                        new StructuredExplanationRun { Text = includeRunMarkup ? "Useful *English*" : "Useful English", Speak = false },
                        new StructuredExplanationRun { Text = " pain", Speak = true },
                        new StructuredExplanationRun { Text = " means suffering.", Speak = false }
                    ]
                }
            ],
            Examples =
            [
                new StructuredExplanationExample { Sentence = "I felt pain after the fall.", Translation = "跌倒后我感到疼痛。" },
                new StructuredExplanationExample { Sentence = "The pain slowly faded.", Translation = "疼痛慢慢消退了。" }
            ],
            Related =
            [
                new StructuredExplanationRelated
                {
                    Term = "ache",
                    Note = [new StructuredExplanationRun { Text = "持续的疼痛", Speak = false }],
                    Example = "I have a dull ache."
                },
                new StructuredExplanationRelated
                {
                    Term = "hurt",
                    Note = [new StructuredExplanationRun { Text = "表示感到疼或使其疼", Speak = false }],
                    Example = "My knee hurts."
                },
                new StructuredExplanationRelated
                {
                    Term = "sore",
                    Note = [new StructuredExplanationRun { Text = "常描述身体部位", Speak = false }],
                    Example = "My throat is sore."
                }
            ],
            Culture = includeCulture
                ? [new StructuredExplanationRun { Text = "This word is common in everyday speech.", Speak = false }]
                : []
        });
    }

    private static object CompletionForOperation(string operation)
    {
        return operation switch
        {
            "detection" => Completion("{\"languageCode\":\"en\",\"confidenceLevel\":0.95}"),
            "story" => Completion("Generated story"),
            "explanation" => Completion(StructuredExplanationJson()),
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

        if (operation == "explanation")
        {
            JsonElement responseFormat = body.GetProperty("response_format");
            responseFormat.GetProperty("type").GetString().Should().Be("json_schema");
            JsonElement jsonSchema = responseFormat.GetProperty("json_schema");
            jsonSchema.GetProperty("strict").GetBoolean().Should().BeTrue();
            JsonElement properties = jsonSchema.GetProperty("schema").GetProperty("properties");
            properties.GetProperty("meanings").GetProperty("minItems").GetInt32().Should().Be(1);
            properties.GetProperty("examples").GetProperty("minItems").GetInt32().Should().Be(2);
            properties.GetProperty("examples").GetProperty("maxItems").GetInt32().Should().Be(4);
            properties.GetProperty("related").GetProperty("minItems").GetInt32().Should().Be(3);
            properties.GetProperty("related").GetProperty("maxItems").GetInt32().Should().Be(5);
        }
        else
        {
            body.TryGetProperty("response_format", out _).Should().BeFalse();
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

        prompt.Should().Contain("Write in Chinese (Simplified), except for English words, phrases and example sentences.");
        prompt.Should().Contain("If the input is a phrase, idiom, or comparison like \"A vs B\", explain the whole phrase or comparison.");
        prompt.Should().Contain("Silently correct the input only when it is clearly a typo of a single English word.");
        prompt.Should().Contain("Prefer practical nuance, register and collocation over dictionary wording. No filler, no closing questions.");
        prompt.Should().Contain("A run is a piece of prose. speak is true only for a run that is entirely English text");
        prompt.Should().Contain("examples: 2 to 4 natural English sentences");
        prompt.Should().Contain("related: 3 to 5 English items");
        prompt.Should().Contain("Plain text only: no Markdown and no brackets as markers.");
        prompt.Should().NotContain("[[target:");
    }

    [Fact]
    public async Task GetMarkdownExplanationWithFallbackAsync_RendersStructuredResponseAndSpeechRanges()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWithJson(Completion(StructuredExplanationJson(includeCulture: false)));
        var service = CreateLanguageService(agent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync(
            "pain",
            "Chinese",
            "English");

        result.IsSuccess.Should().BeTrue();
        result.Markdown.Should().StartWith("**pain**\n\n/peɪn/\n\n## Meanings\n### Core sense\n");
        result.Markdown.Should().Contain("## Examples\n1. I felt pain after the fall.  \n   跌倒后我感到疼痛。");
        result.Markdown.Should().Contain("## Related\n- **ache** 持续的疼痛  \n  I have a dull ache.");
        result.Markdown.Should().NotContain("## Culture");
        result.AnnotatedMarkdown.Should().Contain("**[[target:pain]]**");
        result.SpeechRanges.Should().NotBeNull();

        result.SpeechRanges!
            .Select(range => result.Markdown![range.Start..range.End])
            .Should()
            .BeEquivalentTo(
                [
                    "pain",
                    "pain",
                    "I felt pain after the fall.",
                    "The pain slowly faded.",
                    "ache",
                    "I have a dull ache.",
                    "hurt",
                    "My knee hurts.",
                    "sore",
                    "My throat is sore."
                ]);
    }

    [Fact]
    public void RenderStructuredExplanation_SanitizesTextAndRoundTripsSpeechRanges()
    {
        var fixture = JsonSerializer.Deserialize<StructuredExplanationResponse>(
            StructuredExplanationJson(includeCulture: false))!;
        fixture.Headword = "pa**in[[ ]]";
        fixture.Meanings![0].Explanation![0].Text = "Useful [[English]]\n";
        fixture.Examples![0].Sentence = "**I [[felt]] pain**";
        fixture.Related![0].Term = "ac**he";
        fixture.Related![0].Example = "I [[have]] an ache";

        var result = LanguageService.RenderStructuredExplanation(fixture);

        result.IsSuccess.Should().BeTrue();
        result.Markdown.Should().NotContain("[[");
        result.Markdown.Should().NotContain("]]", "clean Markdown should not contain marker syntax");
        result.Markdown.Should().Contain("**pain**");
        result.Markdown.Should().NotContain("*English*");
        result.Markdown.Should().Contain("Useful English");
        result.Markdown.Should().Contain("1. I felt pain");
        result.AnnotatedMarkdown.Should().NotContain("[[[target:");
        result.AnnotatedMarkdown.Should().NotContain("]]]");

        var reparsed = SpeechAnnotationParser.Normalize(result.AnnotatedMarkdown!);
        reparsed.CleanMarkdown.Should().Be(result.Markdown);
        reparsed.SpeechRanges
            .Select(range => (range.Start, range.End))
            .Should()
            .Equal(result.SpeechRanges!.Select(range => (range.Start, range.End)));
    }

    [Fact]
    public void RenderStructuredExplanation_OmitsEmptyIpaAndCultureSections()
    {
        var fixture = JsonSerializer.Deserialize<StructuredExplanationResponse>(
            StructuredExplanationJson(includeCulture: false))!;
        fixture.Ipa = string.Empty;
        fixture.Culture = [];

        var result = LanguageService.RenderStructuredExplanation(fixture);

        result.IsSuccess.Should().BeTrue();
        result.Markdown.Should().StartWith("**pain**\n\n## Meanings");
        result.Markdown.Should().NotContain("//");
        result.Markdown.Should().NotContain("## Culture");
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("refusal")]
    [InlineData("cut-off")]
    [InlineData("empty-headword")]
    [InlineData("empty-meanings")]
    [InlineData("empty-meaning-title")]
    [InlineData("empty-meaning-runs")]
    [InlineData("empty-sentence")]
    [InlineData("too-few-examples")]
    [InlineData("too-few-related")]
    public async Task GetMarkdownExplanationWithFallbackAsync_UsesNextAgentForEveryUnusableResponse(
        string unusableResponse)
    {
        using var httpTest = new HttpTest();
        RecordingLogger<LanguageService> logger = new();
        var firstAgent = CreateAgent("fixture-first");
        var secondAgent = CreateAgent("fixture-second");
        httpTest
            .RespondWithJson(CreateUnusableCompletion(unusableResponse))
            .RespondWithJson(Completion(StructuredExplanationJson()));
        var service = CreateLanguageService(logger, firstAgent, secondAgent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync(
            "pain",
            "Chinese",
            "English");

        result.IsSuccess.Should().BeTrue();
        result.ModelName.Should().Be("FixtureProvider:fixture-second");
        httpTest.CallLog.Should().HaveCount(2);
        logger.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("Structured explanation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetMarkdownExplanationWithFallbackAsync_ReturnsLastFailureWhenAllStructuredResponsesFail()
    {
        using var httpTest = new HttpTest();
        var firstAgent = CreateAgent("fixture-first");
        var secondAgent = CreateAgent("fixture-second");
        httpTest
            .RespondWithJson(Completion("{"))
            .RespondWithJson(Completion("{"));
        var service = CreateLanguageService(firstAgent, secondAgent);

        var result = await service.GetMarkdownExplanationWithFallbackAsync(
            "pain",
            "Chinese",
            "English");

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("invalid structured JSON");
        httpTest.CallLog.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetMarkdownExplanationAsync_ReturnsRenderedCleanMarkdownWithoutAnnotationMarkers()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWithJson(Completion(StructuredExplanationJson()));
        var service = CreateLanguageService(agent);

        var result = await service.GetMarkdownExplanationAsync(
            agent,
            "pain",
            "English",
            "Chinese");

        result.Should().StartWith("**pain**");
        result.Should().NotContain("[[target:");
    }

    [Fact]
    public async Task GetMarkdownExplanationResultAsync_ReturnsTheHttpStatusOfAFailure_WithoutFallback()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWithJson(new { error = new { code = "insufficient_quota" } }, 429);
        var service = CreateLanguageService(agent, CreateAgent("fallback-model"));

        var result = await service.GetMarkdownExplanationResultAsync(agent, "pain", "English", "Chinese");

        result.IsSuccess.Should().BeFalse();
        result.HttpStatusCode.Should().Be(429);
        httpTest.CallLog.Should().ContainSingle();
    }

    [Fact]
    public async Task GetMarkdownExplanationAsync_ThrowsOnFailure()
    {
        using var httpTest = new HttpTest();
        var agent = CreateAgent("fixture-model");
        httpTest.RespondWith("down", 503);
        var service = CreateLanguageService(agent);

        var act = () => service.GetMarkdownExplanationAsync(agent, "pain", "English", "Chinese");

        await act.Should().ThrowAsync<Exception>().WithMessage("*FixtureProvider:fixture-model*ServiceUnavailable*");
    }

    private static object CreateUnusableCompletion(string responseKind)
    {
        return responseKind switch
        {
            "invalid-json" => Completion("{"),
            "refusal" => Completion(string.Empty, "safety refusal"),
            "cut-off" => Completion(StructuredExplanationJson(), finishReason: "length"),
            "empty-headword" => Completion(StructuredExplanationJson(headword: string.Empty)),
            "empty-meanings" => CompletionWithMutation(response => response.Meanings = []),
            "empty-meaning-title" => CompletionWithMutation(response => response.Meanings![0].Title = string.Empty),
            "empty-meaning-runs" => CompletionWithMutation(response => response.Meanings![0].Explanation = []),
            "empty-sentence" => CompletionWithMutation(response => response.Examples![0].Sentence = string.Empty),
            "too-few-examples" => CompletionWithMutation(response => response.Examples = response.Examples![..1].ToList()),
            "too-few-related" => CompletionWithMutation(response => response.Related = response.Related![..2].ToList()),
            _ => throw new ArgumentException($"Unknown response kind: {responseKind}", nameof(responseKind))
        };
    }

    private static object CompletionWithMutation(Action<StructuredExplanationResponse> mutate)
    {
        var response = JsonSerializer.Deserialize<StructuredExplanationResponse>(StructuredExplanationJson())!;
        mutate(response);
        return Completion(JsonSerializer.Serialize(response));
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
