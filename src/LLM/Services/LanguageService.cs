using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Api.Framework.Options;
using Flurl.Http;
using LLM.Models;
using Microsoft.Extensions.Logging;

namespace LLM.Services;

/// <summary>
/// Language Service, fully utilizing Flurl features
/// </summary>
public class LanguageService(IConfigurationService configurationService, ILogger<LanguageService> logger) : ILanguageService
{
    // The app shows a single line break as a space, so lines that must stay apart need this.
    private const string MarkdownHardBreak = "  ";
    private const int ExplanationTimeoutSeconds = 12;
    private const int ExplanationMaxCompletionTokens = 4096;
    private const int StoryMaxCompletionTokens = 2048;
    private const int LanguageDetectionMaxCompletionTokens = 100;
    private static readonly JsonSerializerOptions StructuredExplanationJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    internal static string BuildExplanationSystemPrompt(string nativeLanguageName, string learningLanguageName)
    {
        return $$"""
                 You are a multilingual language tutor with strong real-world cultural and usage knowledge.
                 The user is a native {{nativeLanguageName}} speaker learning {{learningLanguageName}}. They may know dictionary meanings, but they need practical usage, nuance, and examples.

                 Rules:
                 - Write in {{nativeLanguageName}}, except for {{learningLanguageName}} words, phrases and example sentences.
                 - If the input is a phrase, idiom, or comparison like "A vs B", explain the whole phrase or comparison.
                 - Silently correct the input only when it is clearly a typo of a single {{learningLanguageName}} word. Never mention the typo.
                 - If the input is not in {{learningLanguageName}}, the headword is what it is usually called in {{learningLanguageName}}; explain the main differences if there are several options.
                 - Prefer practical nuance, register and collocation over dictionary wording. No filler, no closing questions.

                 Fields:
                 - headword: only the canonical {{learningLanguageName}} word or phrase.
                 - ipa: IPA without slashes, or an empty string.
                 - headings: a short section title in {{nativeLanguageName}} for each of the four sections.
                 - meanings: one item per clearly different sense. title is a short {{nativeLanguageName}} label. explanation is the prose, split into runs.
                 - A run is a piece of prose. speak is true only for a run that is entirely {{learningLanguageName}} text; {{nativeLanguageName}} text, IPA and punctuation between runs have speak false. Joined in order, the runs must read as normal text, with spaces included.
                 - examples: 2 to 4 natural {{learningLanguageName}} sentences, each with a {{nativeLanguageName}} translation.
                 - related: 3 to 5 {{learningLanguageName}} items; note is a short {{nativeLanguageName}} usage note in runs; example is a very short {{learningLanguageName}} sentence.
                 - culture: runs, only when it materially helps; otherwise an empty array.
                 - Plain text only: no Markdown and no brackets as markers.
                 """;
    }

    internal static Dictionary<string, object?> BuildExplanationResponseFormat()
    {
        var runSchema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["text"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["speak"] = new Dictionary<string, object?> { ["type"] = "boolean" }
            },
            "text",
            "speak");

        var headingsSchema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["meanings"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["examples"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["related"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["culture"] = new Dictionary<string, object?> { ["type"] = "string" }
            },
            "meanings",
            "examples",
            "related",
            "culture");

        var meaningSchema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["title"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["explanation"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = runSchema
                }
            },
            "title",
            "explanation");

        var exampleSchema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["sentence"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["translation"] = new Dictionary<string, object?> { ["type"] = "string" }
            },
            "sentence",
            "translation");

        var relatedSchema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["term"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["note"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = runSchema
                },
                ["example"] = new Dictionary<string, object?> { ["type"] = "string" }
            },
            "term",
            "note",
            "example");

        var schema = BuildObjectSchema(
            new Dictionary<string, object?>
            {
                ["headword"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["ipa"] = new Dictionary<string, object?> { ["type"] = "string" },
                ["headings"] = headingsSchema,
                ["meanings"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = meaningSchema,
                    ["minItems"] = 1,
                    ["maxItems"] = 8
                },
                ["examples"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = exampleSchema,
                    ["minItems"] = 2,
                    ["maxItems"] = 4
                },
                ["related"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = relatedSchema,
                    ["minItems"] = 3,
                    ["maxItems"] = 5
                },
                ["culture"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = runSchema
                }
            },
            "headword",
            "ipa",
            "headings",
            "meanings",
            "examples",
            "related",
            "culture");

        return new Dictionary<string, object?>
        {
            ["type"] = "json_schema",
            ["json_schema"] = new Dictionary<string, object?>
            {
                ["name"] = "word_explanation",
                ["strict"] = true,
                ["schema"] = schema
            }
        };
    }

    private static Dictionary<string, object?> BuildObjectSchema(
        Dictionary<string, object?> properties,
        params string[] required)
    {
        return new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false
        };
    }

    /// <summary>
    /// Orders the agents for explanations: the preferred models first, then the rest as declared.
    /// </summary>
    public static IReadOnlyList<Agent> SelectExplanationAgents(
        IEnumerable<Agent> agents,
        IEnumerable<string> preferredExplanationModels)
    {
        var allAgents = agents.ToList();
        var agentsByModel = allAgents.ToLookup(agent => agent.ModelName, StringComparer.OrdinalIgnoreCase);
        var selectedAgents = new List<Agent>();

        foreach (var modelName in preferredExplanationModels)
        {
            var matchingAgent = agentsByModel[modelName].FirstOrDefault();
            if (matchingAgent != null)
            {
                selectedAgents.Add(matchingAgent);
            }
        }

        foreach (var agent in allAgents)
        {
            if (!selectedAgents.Contains(agent))
            {
                selectedAgents.Add(agent);
            }
        }

        return selectedAgents;
    }

    private static double GetElapsedMilliseconds(Stopwatch stopwatch)
    {
        return Math.Round(stopwatch.Elapsed.TotalMilliseconds, 1);
    }

    internal static Dictionary<string, object?> BuildChatCompletionRequest(
        Agent agent,
        string systemPrompt,
        string userPrompt,
        float temperature,
        int maxCompletionTokens,
        object? responseFormat = null)
    {
        var requestData = new Dictionary<string, object?>
        {
            ["model"] = agent.ModelName,
            ["messages"] = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            },
            ["temperature"] = temperature
        };

        if (string.Equals(agent.Provider, "OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            requestData["reasoning_effort"] = "none";
            requestData["max_completion_tokens"] = maxCompletionTokens;
        }
        else
        {
            requestData["max_tokens"] = maxCompletionTokens;

            if (string.Equals(agent.Provider, "OpenRouter", StringComparison.OrdinalIgnoreCase))
            {
                requestData["reasoning"] = new
                {
                    effort = "none",
                    exclude = true
                };
            }
        }

        if (responseFormat != null)
        {
            requestData["response_format"] = responseFormat;
        }

        return requestData;
    }

    private static string? ExtractErrorCode(string? errorContent)
    {
        if (string.IsNullOrWhiteSpace(errorContent))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(errorContent);
            var root = document.RootElement;
            if (TryGetErrorCode(root, out var errorCode))
            {
                return errorCode;
            }

            if (root.TryGetProperty("error", out var error) && TryGetErrorCode(error, out errorCode))
            {
                return errorCode;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static bool TryGetErrorCode(JsonElement element, out string? errorCode)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("code", out var code))
        {
            errorCode = code.ValueKind switch
            {
                JsonValueKind.String => code.GetString(),
                JsonValueKind.Number => code.GetRawText(),
                _ => null
            };
            return errorCode != null;
        }

        errorCode = null;
        return false;
    }

    private static (int? HttpStatusCode, string? ErrorCode) GetTransportFailureDetails(Exception exception)
    {
        if (exception is FlurlHttpTimeoutException || exception is TaskCanceledException)
        {
            return (null, "timeout");
        }

        if (exception is FlurlHttpException flurlException)
        {
            return (flurlException.StatusCode, null);
        }

        return (null, null);
    }

    private void LogFallback(
        Agent failedAgent,
        Agent nextAgent,
        int? httpStatusCode,
        string? errorCode)
    {
        logger.LogWarning(
            "LLM request failed; falling back to next agent. Provider={Provider}, Model={Model}, HttpStatus={HttpStatus}, ErrorCode={ErrorCode}, NextProvider={NextProvider}, NextModel={NextModel}",
            failedAgent.Provider,
            failedAgent.ModelName,
            httpStatusCode,
            errorCode,
            nextAgent.Provider,
            nextAgent.ModelName);
    }

    internal static bool TryValidateStructuredExplanation(
        StructuredExplanationResponse? response,
        out string reason)
    {
        if (response == null)
        {
            reason = "structured response was empty";
            return false;
        }

        if (!HasStructuredText(response.Headword, true))
        {
            reason = "headword was empty";
            return false;
        }

        if (response.Ipa == null)
        {
            reason = "ipa was missing";
            return false;
        }

        if (response.Headings == null ||
            response.Headings.Meanings == null ||
            response.Headings.Examples == null ||
            response.Headings.Related == null ||
            response.Headings.Culture == null)
        {
            reason = "one or more headings were missing";
            return false;
        }

        if (response.Meanings == null || response.Meanings.Count is < 1 or > 8)
        {
            reason = "meanings count was outside 1-8";
            return false;
        }

        foreach (var meaning in response.Meanings)
        {
            if (meaning == null || !HasStructuredText(meaning.Title, true))
            {
                reason = "a meaning title was empty";
                return false;
            }

            if (!HasStructuredRunText(meaning.Explanation))
            {
                reason = "a meaning explanation had no text runs";
                return false;
            }
        }

        if (response.Examples == null || response.Examples.Count is < 2 or > 4)
        {
            reason = "examples count was outside 2-4";
            return false;
        }

        foreach (var example in response.Examples)
        {
            if (example == null || !HasStructuredText(example.Sentence, true))
            {
                reason = "an example sentence was empty";
                return false;
            }

            if (example.Translation == null)
            {
                reason = "an example translation was missing";
                return false;
            }
        }

        if (response.Related == null || response.Related.Count is < 3 or > 5)
        {
            reason = "related item count was outside 3-5";
            return false;
        }

        foreach (var related in response.Related)
        {
            if (related == null || !HasStructuredText(related.Term, true))
            {
                reason = "a related term was empty";
                return false;
            }

            if (related.Note == null || related.Example == null ||
                !HasStructuredText(related.Example, true))
            {
                reason = "a related item was incomplete";
                return false;
            }
        }

        if (response.Culture == null)
        {
            reason = "culture was missing";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    internal static ExplanationResult RenderStructuredExplanation(StructuredExplanationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var markdown = new StringBuilder();
        var headword = SanitizeStructuredText(response.Headword, true);
        markdown.Append("**")
            .Append(CreateTargetMarker(headword))
            .AppendLine("**");

        var ipa = SanitizeStructuredText(response.Ipa, true);
        if (!string.IsNullOrEmpty(ipa))
        {
            markdown.AppendLine()
                .Append('/')
                .Append(ipa)
                .AppendLine("/");
        }

        AppendMeanings(markdown, response.Headings?.Meanings, response.Meanings);
        AppendExamples(markdown, response.Headings?.Examples, response.Examples);
        AppendRelated(markdown, response.Headings?.Related, response.Related);

        var culture = RenderRuns(response.Culture).Trim();
        if (!string.IsNullOrEmpty(culture))
        {
            AppendSectionHeading(markdown, response.Headings?.Culture);
            markdown.AppendLine(culture);
        }

        var normalized = SpeechAnnotationParser.Normalize(markdown.ToString().TrimEnd());
        return new ExplanationResult
        {
            IsSuccess = normalized.IsRecoverable,
            Markdown = normalized.CleanMarkdown,
            AnnotatedMarkdown = normalized.PersistedSource,
            SpeechRanges = normalized.SpeechRanges
        };
    }

    private static void AppendMeanings(
        StringBuilder markdown,
        string? heading,
        IEnumerable<StructuredExplanationMeaning>? meanings)
    {
        AppendSectionHeading(markdown, heading);
        if (meanings == null)
        {
            return;
        }

        var index = 0;
        foreach (var meaning in meanings)
        {
            if (meaning == null)
            {
                continue;
            }

            if (index++ > 0)
            {
                markdown.AppendLine();
            }

            markdown.Append("### ")
                .AppendLine(SanitizeStructuredText(meaning.Title, true));
            var explanation = RenderRuns(meaning.Explanation).Trim();
            if (!string.IsNullOrEmpty(explanation))
            {
                markdown.AppendLine(explanation);
            }
        }
    }

    private static void AppendExamples(
        StringBuilder markdown,
        string? heading,
        IEnumerable<StructuredExplanationExample>? examples)
    {
        AppendSectionHeading(markdown, heading);
        if (examples == null)
        {
            return;
        }

        var index = 0;
        foreach (var example in examples)
        {
            if (example == null)
            {
                continue;
            }

            if (index++ > 0)
            {
                markdown.AppendLine();
            }

            markdown.Append(index)
                .Append(". ")
                .Append(CreateTargetMarker(SanitizeStructuredText(example.Sentence, true)))
                .AppendLine(MarkdownHardBreak);

            var translation = SanitizeStructuredText(example.Translation, true);
            if (!string.IsNullOrEmpty(translation))
            {
                markdown.Append("   ")
                    .AppendLine(translation);
            }
        }
    }

    private static void AppendRelated(
        StringBuilder markdown,
        string? heading,
        IEnumerable<StructuredExplanationRelated>? relatedItems)
    {
        AppendSectionHeading(markdown, heading);
        if (relatedItems == null)
        {
            return;
        }

        var index = 0;
        foreach (var related in relatedItems)
        {
            if (related == null)
            {
                continue;
            }

            if (index++ > 0)
            {
                markdown.AppendLine();
            }

            markdown.Append("- **")
                .Append(CreateTargetMarker(SanitizeStructuredText(related.Term, true)))
                .Append("**");

            var note = RenderRuns(related.Note).Trim();
            if (!string.IsNullOrEmpty(note))
            {
                markdown.Append(' ').Append(note);
            }

            markdown.AppendLine(MarkdownHardBreak);
            var example = SanitizeStructuredText(related.Example, true);
            if (!string.IsNullOrEmpty(example))
            {
                markdown.Append("  ")
                    .AppendLine(CreateTargetMarker(example));
            }
        }
    }

    private static void AppendSectionHeading(StringBuilder markdown, string? heading)
    {
        markdown.AppendLine();
        var safeHeading = SanitizeStructuredText(heading, true);
        if (!string.IsNullOrEmpty(safeHeading))
        {
            markdown.Append("## ").AppendLine(safeHeading);
        }
    }

    private static string RenderRuns(IEnumerable<StructuredExplanationRun>? runs)
    {
        if (runs == null)
        {
            return string.Empty;
        }

        var rendered = new StringBuilder();
        foreach (var run in runs)
        {
            if (run == null)
            {
                continue;
            }

            var text = SanitizeStructuredText(run.Text, false);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            rendered.Append(run.Speak ? CreateTargetMarker(text) : text);
        }

        return rendered.ToString();
    }

    private static bool HasStructuredRunText(IEnumerable<StructuredExplanationRun>? runs)
    {
        return runs != null && runs.Any(run => run != null && HasStructuredText(run.Text, false));
    }

    private static bool HasStructuredText(string? text, bool trim)
    {
        return !string.IsNullOrWhiteSpace(SanitizeStructuredText(text, trim));
    }

    private static string SanitizeStructuredText(string? text, bool trim)
    {
        var sanitized = (text ?? string.Empty)
            .Replace("*", string.Empty)
            .Replace("`", string.Empty)
            .Replace("[", string.Empty)
            .Replace("]", string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ');

        return trim ? sanitized.Trim() : sanitized;
    }

    private static string CreateTargetMarker(string text)
    {
        return $"[[target:{text}]]";
    }

    /// <summary>
    /// Get Markdown formatted explanation using Flurl features
    /// </summary>
    /// <param name="inputText">Input text</param>
    /// <param name="nativeLanguageName"></param>
    /// <param name="learningLanguageName">Learning language</param>
    /// <param name="agent"></param>
    /// <returns>Explanation result</returns>
    private async Task<ExplanationResult> GetMarkdownExplanationAsync(
        string inputText,
        string nativeLanguageName,
        string learningLanguageName,
        Agent agent,
        int fallbackIndex)
    {
        var methodStopwatch = Stopwatch.StartNew();
        var providerHttpMs = 0d;
        var responseParseMs = 0d;
        var httpStatusCode = default(int?);
        var success = false;
        var errorMessage = string.Empty;
        string? errorCode = null;
        var modelName = $"{agent.Provider}:{agent.ModelName}";
        var userPrompt = $"My input is: {inputText}";
        var systemPrompt = BuildExplanationSystemPrompt(nativeLanguageName, learningLanguageName);

        // Validate input
        if (string.IsNullOrEmpty(inputText))
            throw new ArgumentException("Input text cannot be empty", nameof(inputText));
        if (string.IsNullOrEmpty(learningLanguageName))
            throw new ArgumentException("Learning language cannot be empty", nameof(learningLanguageName));
        if (string.IsNullOrEmpty(agent.BaseUrl) || string.IsNullOrEmpty(agent.ApiKey) || string.IsNullOrEmpty(agent.ModelName))
            throw new ArgumentException("At least one of the Agent data is null", nameof(agent));

        try
        {
            var apiUrl = agent.BaseUrl.TrimEnd('/') + "/chat/completions";
            var requestData = BuildChatCompletionRequest(
                agent,
                systemPrompt,
                userPrompt,
                0.1f,
                ExplanationMaxCompletionTokens,
                BuildExplanationResponseFormat());

            var providerStopwatch = Stopwatch.StartNew();

            var response = await apiUrl
                .WithHeader("Authorization", $"Bearer {agent.ApiKey}")
                .WithTimeout(TimeSpan.FromSeconds(ExplanationTimeoutSeconds))
                .AllowHttpStatus("4xx,5xx")
                .PostJsonAsync(requestData);

            providerStopwatch.Stop();
            providerHttpMs = GetElapsedMilliseconds(providerStopwatch);
            httpStatusCode = (int)response.ResponseMessage.StatusCode;

            if (!response.ResponseMessage.IsSuccessStatusCode)
            {
                var errorContent = await response.GetStringAsync();
                errorMessage = $"HTTP {response.ResponseMessage.StatusCode}: {errorContent}";
                logger.LogWarning("API request failed for word '{InputText}' with {ModelName}: {ErrorMessage}",
                    inputText, modelName, errorMessage);

                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    HttpStatusCode = httpStatusCode,
                    ErrorMessage = errorMessage,
                    ErrorCode = ExtractErrorCode(errorContent)
                };
            }

            var parseStopwatch = Stopwatch.StartNew();
            var apiResponse = await response.GetJsonAsync<ApiCompletionResponse>();
            parseStopwatch.Stop();
            responseParseMs = GetElapsedMilliseconds(parseStopwatch);

            if (apiResponse?.Choices == null || apiResponse.Choices.Length == 0)
            {
                var fullResponse = JsonSerializer.Serialize(apiResponse);
                errorMessage = $"API response contains no choices. Full response: {fullResponse}";
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            var firstChoice = apiResponse.Choices[0];
            if (!string.IsNullOrWhiteSpace(firstChoice?.Message?.Refusal))
            {
                errorMessage = $"API response was refused: {firstChoice.Message.Refusal}";
                logger.LogWarning("Structured explanation was refused for word '{InputText}' with {ModelName}",
                    inputText, modelName);
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            if (string.Equals(firstChoice?.FinishReason, "length", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(firstChoice?.FinishReason, "max_tokens", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "API response was cut off before the structured explanation was complete.";
                logger.LogWarning("Structured explanation was cut off for word '{InputText}' with {ModelName}",
                    inputText, modelName);
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            if (firstChoice?.Message?.Content == null || string.IsNullOrWhiteSpace(firstChoice.Message.Content))
            {
                var fullResponse = JsonSerializer.Serialize(apiResponse);
                errorMessage = $"API response choice contains no valid content. Full response: {fullResponse}";
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            var rawJson = firstChoice.Message.Content.Trim();
            StructuredExplanationResponse? structuredResponse;
            try
            {
                structuredResponse = JsonSerializer.Deserialize<StructuredExplanationResponse>(
                    rawJson,
                    StructuredExplanationJsonOptions);
            }
            catch (JsonException jsonException)
            {
                errorMessage = $"API response contained invalid structured JSON: {jsonException.Message}";
                logger.LogWarning("Structured explanation JSON was invalid for word '{InputText}' with {ModelName}",
                    inputText, modelName);
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            if (!TryValidateStructuredExplanation(structuredResponse, out var validationError))
            {
                errorMessage = $"Structured explanation was unusable: {validationError}";
                logger.LogWarning("Structured explanation was rejected for word '{InputText}' with {ModelName}: {Reason}",
                    inputText, modelName, validationError);
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            var renderedResult = RenderStructuredExplanation(structuredResponse!);
            if (!renderedResult.IsSuccess)
            {
                errorMessage = "Structured explanation could not be rendered into recoverable Markdown.";
                logger.LogWarning("Structured explanation rendering failed for word '{InputText}' with {ModelName}",
                    inputText, modelName);
                return new ExplanationResult
                {
                    IsSuccess = false,
                    ModelName = modelName,
                    ErrorMessage = errorMessage
                };
            }

            success = true;

            return new ExplanationResult
            {
                IsSuccess = true,
                Markdown = renderedResult.Markdown,
                ModelName = modelName,
                AnnotatedMarkdown = renderedResult.AnnotatedMarkdown,
                SpeechRanges = renderedResult.SpeechRanges
            };
        }
        catch (JsonException ex)
        {
            errorMessage = $"An exception occurred while parsing structured JSON: {ex.Message}";
            logger.LogWarning(ex, "GetMarkdownExplanationAsync received invalid structured JSON for word '{InputText}' with {ModelName}",
                inputText, modelName);

            return new ExplanationResult
            {
                IsSuccess = false,
                ModelName = modelName,
                ErrorMessage = errorMessage
            };
        }
        catch (Exception ex)
        {
            (httpStatusCode, errorCode) = GetTransportFailureDetails(ex);
            errorMessage = $"An exception occurred: {ex.Message}";
            logger.LogError(ex, "GetMarkdownExplanationAsync failed for word '{InputText}' with {ModelName}",
                inputText, modelName);

            return new ExplanationResult
            {
                IsSuccess = false,
                ModelName = modelName,
                HttpStatusCode = httpStatusCode,
                ErrorMessage = errorMessage,
                ErrorCode = errorCode
            };
        }
        finally
        {
            methodStopwatch.Stop();
            logger.LogInformation(
                "GetMarkdownExplanationAsync timing for word '{InputText}': model_name={ModelName}, fallback_index={FallbackIndex}, success={Success}, provider_http_ms={ProviderHttpMs}, response_parse_ms={ResponseParseMs}, total_ms={TotalMs}, system_prompt_chars={SystemPromptChars}, user_prompt_chars={UserPromptChars}, http_status={HttpStatusCode}",
                inputText,
                modelName,
                fallbackIndex,
                success,
                providerHttpMs,
                responseParseMs,
                GetElapsedMilliseconds(methodStopwatch),
                systemPrompt.Length,
                userPrompt.Length,
                httpStatusCode);

            if (!success && !string.IsNullOrWhiteSpace(errorMessage))
            {
                logger.LogWarning("Explanation request did not succeed for word '{InputText}': model_name={ModelName}, fallback_index={FallbackIndex}, error={ErrorMessage}",
                    inputText, modelName, fallbackIndex, errorMessage);
            }
        }
    }

    /// <summary>
    /// Attempt to get explanation using multiple models, trying in sequence until successful
    /// </summary>
    public async Task<ExplanationResult> GetMarkdownExplanationWithFallbackAsync(
        string inputText,
        string nativeLanguage,
        string targetLanguage)
    {
        var overallStopwatch = Stopwatch.StartNew();
        var explanationAgents = SelectExplanationAgents(configurationService.Agents, configurationService.PreferredExplanationModels);
        var attemptLimit = explanationAgents.Count;
        var attempts = 0;
        var lastModelName = string.Empty;
        var lastFallbackIndex = -1;
        var result = new ExplanationResult
        {
            IsSuccess = false,
            ErrorMessage = "No explanation models are configured."
        };

        if (attemptLimit == 0)
        {
            overallStopwatch.Stop();
            logger.LogError("GetMarkdownExplanationWithFallbackAsync cannot run for word '{InputText}' because no explanation models are configured",
                inputText);
            logger.LogInformation(
                "GetMarkdownExplanationWithFallbackAsync timing for word '{InputText}': success={Success}, attempts={Attempts}, total_ms={TotalMs}, model_name={ModelName}, fallback_index={FallbackIndex}",
                inputText,
                false,
                attempts,
                GetElapsedMilliseconds(overallStopwatch),
                lastModelName,
                lastFallbackIndex);
            return result;
        }

        for (var agentIndex = 0; agentIndex < attemptLimit; agentIndex++)
        {
            var agent = explanationAgents[agentIndex];
            attempts++;
            lastModelName = $"{agent.Provider}:{agent.ModelName}";
            lastFallbackIndex = agentIndex;

            result = await GetMarkdownExplanationAsync(inputText, nativeLanguage, targetLanguage, agent, agentIndex);

            if (result.IsSuccess)
            {
                overallStopwatch.Stop();
                logger.LogInformation(
                    "GetMarkdownExplanationWithFallbackAsync timing for word '{InputText}': success={Success}, attempts={Attempts}, total_ms={TotalMs}, model_name={ModelName}, fallback_index={FallbackIndex}",
                    inputText,
                    true,
                    attempts,
                    GetElapsedMilliseconds(overallStopwatch),
                    result.ModelName,
                    agentIndex);
                return result;
            }

            if (agentIndex + 1 < attemptLimit)
            {
                LogFallback(
                    agent,
                    explanationAgents[agentIndex + 1],
                    result.HttpStatusCode,
                    result.ErrorCode);
            }
        }

        overallStopwatch.Stop();
        logger.LogError("All preferred explanation models failed for word '{InputText}'. Last error: {ErrorMessage}",
            inputText, result.ErrorMessage);
        logger.LogInformation(
            "GetMarkdownExplanationWithFallbackAsync timing for word '{InputText}': success={Success}, attempts={Attempts}, total_ms={TotalMs}, model_name={ModelName}, fallback_index={FallbackIndex}",
            inputText,
            false,
            attempts,
            GetElapsedMilliseconds(overallStopwatch),
            lastModelName,
            lastFallbackIndex);

        return result;
    }

    /// <summary>
    /// Attempt to generate story using multiple models, trying in sequence until successful
    /// </summary>
    public async Task<StoryResult> GetStoryWithFallbackAsync(string words, string languageName, string nativeLanguageName)
    {
        List<Agent> agents = configurationService.Agents;
        StoryResult result = new StoryResult();
        for (var agentIndex = 0; agentIndex < agents.Count; agentIndex++)
        {
            Agent agent = agents[agentIndex];
            result = await GetStoryAsync(words, languageName, nativeLanguageName, agent);
            if (result.IsSuccess)
            {
                return result;
            }

            if (agentIndex + 1 < agents.Count)
            {
                LogFallback(
                    agent,
                    agents[agentIndex + 1],
                    result.HttpStatusCode,
                    result.ErrorCode);
            }
        }

        return result;
    }

    /// <summary>
    /// Generate story using a specific agent
    /// </summary>
    /// <param name="words">Comma-separated list of vocabulary words</param>
    /// <param name="languageName">Language to write the story in</param>
    /// <param name="nativeLanguageName">User's native language for explanations</param>
    /// <param name="agent">Agent configuration</param>
    /// <returns>Story generation result</returns>
    private async Task<StoryResult> GetStoryAsync(string words, string languageName, string nativeLanguageName, Agent agent)
    {
        // Validate input
        if (string.IsNullOrEmpty(words))
            throw new ArgumentException("Words cannot be empty", nameof(words));
        if (string.IsNullOrEmpty(languageName))
            throw new ArgumentException("Language name cannot be empty", nameof(languageName));
        if (string.IsNullOrEmpty(nativeLanguageName))
            throw new ArgumentException("Native language name cannot be empty", nameof(nativeLanguageName));
        if (string.IsNullOrEmpty(agent.BaseUrl) || string.IsNullOrEmpty(agent.ApiKey) || string.IsNullOrEmpty(agent.ModelName))
            throw new ArgumentException("At least one of the Agent data is null", nameof(agent));

        try
        {
            // Build the complete API endpoint
            var apiUrl = agent.BaseUrl.TrimEnd('/') + "/chat/completions";

            // Build the story generation prompt
            var userPrompt = $"Write a story using these words: {words}";
            var systemPrompt = $"""
                                You are a story generator that helps language learners remember vocabulary.

                                USER'S NATIVE LANGUAGE: {nativeLanguageName}
                                TARGET STORY LANGUAGE: {languageName}

                                CRITICAL FORMATTING RULES:
                                1. User target words: MUST use __word__ (explanation in {nativeLanguageName})
                                2. Complex words YOU add: MUST use **word** (explanation in {nativeLanguageName})
                                3. NEVER mix these formats.
                                4. ALL explanations MUST be in the user's native language: {nativeLanguageName}

                                PHRASE HANDLING RULES:
                                1. Multi-word phrases (like "go off", "look up") are SINGLE UNITS - never split them
                                2. Highlight ALL inflected forms: if user gives "go off", also highlight "went off", "going off", "goes off"
                                3. Apply same logic to all phrasal verbs and multi-word expressions
                                4. Each variation needs proper formatting and explanation

                                CROSS-LANGUAGE WORD HANDLING:
                                5. If user provides words in {nativeLanguageName} or other non-{languageName} languages, ALWAYS translate them to {languageName} equivalents first
                                6. NEVER insert non-{languageName} words directly into the {languageName} story text
                                7. Format: __[{languageName}_word]__ ([original_word])
                                8. Example: If user gives "梳理", write "The team decided to __organize__ (梳理) their thoughts"
                                9. WRONG: "The team decided to 梳理 (organize) their thoughts"
                                10. This maintains {languageName} story flow while teaching proper vocabulary

                                EXAMPLE: If user gives "negotiate, deadline, go off":
                                "The __deadline__ (截止日期) was approaching, so Maya had to __negotiate__ (协商) with her **supervisor** (主管). The alarm __went off__ (响起) at 6 AM."

                                REQUIREMENTS:
                                - Write 150-250 words in {languageName} (keep it concise and engaging)
                                - MANDATORY: Every underline word MUST have (explanation in {nativeLanguageName})
                                - MANDATORY: Every bold word MUST have (explanation in {nativeLanguageName})
                                - Add at least 3-5 complex words with bold formatting
                                - Output ONLY the story, no extra text

                                WRONG: "__Saturday__ Emily went hiking" or "The alarm __went__ __off__"
                                CORRECT: "__Saturday__ (星期六) Emily went **hiking** (远足)" or "The alarm __went off__ (响起)"
                                """;

            var requestData = BuildChatCompletionRequest(
                agent,
                systemPrompt,
                userPrompt,
                0.7f,
                StoryMaxCompletionTokens);

            // Use Flurl's fluent API to send request with proper error handling
            var response = await apiUrl
                .WithHeader("Authorization", $"Bearer {agent.ApiKey}")
                .WithTimeout(TimeSpan.FromSeconds(30))
                .AllowHttpStatus("4xx,5xx")
                .PostJsonAsync(requestData);

            if (!response.ResponseMessage.IsSuccessStatusCode)
            {
                var errorContent = await response.GetStringAsync();
                return new StoryResult
                {
                    IsSuccess = false,
                    ModelName = agent.ModelName,
                    HttpStatusCode = (int)response.ResponseMessage.StatusCode,
                    ErrorMessage = $"HTTP {response.ResponseMessage.StatusCode}: {errorContent}",
                    ErrorCode = ExtractErrorCode(errorContent)
                };
            }

            var apiResponse = await response.GetJsonAsync<ApiCompletionResponse>();

            // Parse the response with better validation
            if (apiResponse?.Choices == null || apiResponse.Choices.Length == 0)
            {
                var fullResponse = JsonSerializer.Serialize(apiResponse);
                return new StoryResult
                {
                    IsSuccess = false,
                    ModelName = agent.ModelName,
                    ErrorMessage = $"API response contains no choices. Full response: {fullResponse}"
                };
            }

            var firstChoice = apiResponse.Choices[0];
            var content = firstChoice.Message?.Content?.Trim();

            if (string.IsNullOrEmpty(content))
            {
                return new StoryResult
                {
                    IsSuccess = false,
                    ModelName = agent.ModelName,
                    ErrorMessage = "API returned empty content"
                };
            }

            return new StoryResult
            {
                IsSuccess = true,
                Content = content,
                ModelName = agent.ModelName
            };
        }
        catch (Exception ex)
        {
            var failure = GetTransportFailureDetails(ex);
            return new StoryResult
            {
                IsSuccess = false,
                ModelName = agent.ModelName,
                HttpStatusCode = failure.HttpStatusCode,
                ErrorMessage = $"Exception during API call: {ex.Message}",
                ErrorCode = failure.ErrorCode
            };
        }
    }

    public async Task<LanguageDetectionResult> GetDetectedLanguageWithFallbackAsync(string text)
    {
        List<Agent> agents = configurationService.Agents;
        LanguageDetectionResult result = new LanguageDetectionResult();
        for (var agentIndex = 0; agentIndex < agents.Count; agentIndex++)
        {
            Agent agent = agents[agentIndex];
            result = await GetDetectedLanguageAsync(text, agent);
            if (result.IsSuccessful)
            {
                return result;
            }

            if (agentIndex + 1 < agents.Count)
            {
                LogFallback(
                    agent,
                    agents[agentIndex + 1],
                    result.HttpStatusCode,
                    result.ErrorCode);
            }
        }

        return result;
    }

    /// <summary>
    /// Get an explanation using a specific agent (no fallback). A provider failure or an unusable
    /// answer comes back as a result with <see cref="ExplanationResult.IsSuccess"/> false.
    /// </summary>
    public async Task<ExplanationResult> GetMarkdownExplanationResultAsync(
        Agent agent,
        string wordText,
        string learningLanguageInEnglish,
        string explanationLanguageInEnglish)
    {
        return await GetMarkdownExplanationAsync(
            wordText,
            explanationLanguageInEnglish,
            learningLanguageInEnglish,
            agent,
            0);
    }

    /// <summary>
    /// Get clean Markdown using a specific agent (no fallback).
    /// </summary>
    public async Task<string> GetMarkdownExplanationAsync(
        Agent agent,
        string wordText,
        string learningLanguageInEnglish,
        string explanationLanguageInEnglish)
    {
        var result = await GetMarkdownExplanationResultAsync(
            agent,
            wordText,
            learningLanguageInEnglish,
            explanationLanguageInEnglish);

        if (!result.IsSuccess)
        {
            throw new Exception($"Failed to generate explanation with {agent.Provider}:{agent.ModelName}: {result.ErrorMessage}");
        }

        return result.Markdown ?? string.Empty;
    }

    /// <summary>
    /// Detects the language of the given text and returns LanguageDetectionResult that contains the language code along with the confidence level.
    /// This method uses the existing LLM client for language detection.
    /// </summary>
    /// <param name="text">The input text to detect the language of.</param>
    /// <param name="agent">The Agent object containing configuration details.</param>
    /// <returns>A LanguageDetectionResult object containing the detected language and confidence.</returns>
    private async Task<LanguageDetectionResult> GetDetectedLanguageAsync(string text, Agent agent)
    {
        // Validate input
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Text cannot be empty", nameof(text));
        if (agent == null) throw new ArgumentException("Agent configuration cannot be null", nameof(agent));
        if (string.IsNullOrEmpty(agent.BaseUrl))
            throw new ArgumentException("Base URL cannot be empty", nameof(agent.BaseUrl));
        if (string.IsNullOrEmpty(agent.ApiKey))
            throw new ArgumentException("API key cannot be empty", nameof(agent.ApiKey));
        if (string.IsNullOrEmpty(agent.ModelName))
            throw new ArgumentException("Model name cannot be empty", nameof(agent.ModelName));

        // Build the prompt
        const string systemPrompt = """
                                    <language_detection>
                                        <role>
                                            <description>You are a language detection expert capable of identifying the language of given text snippets.</description>
                                        </role>
                                        <task>
                                            <action>Detect the language of the given text and provide a valid pure JSON string without any formatting, explanations or markdown.</action>
                                            <requirements>
                                                1. Return ONLY a valid JSON object with no additional formatting, explanations, or markdown
                                                2. For Chinese text detection:
                                                   - Use 'zh-CN' for 简体字
                                                   - Use 'zh-TW' for 繁体字
                                                3. Use standard ISO 639-1 codes for other languages (e.g., 'en', 'fr', 'es', 'de', 'ja', 'ko')
                                                4. Confidence should be a decimal between 0.0 and 1.0
                                                5. 请务必仔细检查是否繁体字，不要见了简体的"中华民国"也返回 zh-TW
                                            </requirements>
                                        </task>
                                        <exampleResponse>
                                            {"languageCode": "en", "confidenceLevel": 0.95}
                                        </exampleResponse>
                                    </language_detection>
                                    """;

        var userPrompt = $"input text is: {text}";

        try
        {
            var requestData = BuildChatCompletionRequest(
                agent,
                systemPrompt,
                userPrompt,
                0.1f,
                LanguageDetectionMaxCompletionTokens);

            var apiUrl = agent.BaseUrl.TrimEnd('/') + "/chat/completions";
            var response = await apiUrl
                .WithHeader("Authorization", $"Bearer {agent.ApiKey}")
                .WithTimeout(TimeSpan.FromSeconds(15))
                .AllowHttpStatus("4xx,5xx")
                .PostJsonAsync(requestData);

            if (!response.ResponseMessage.IsSuccessStatusCode)
            {
                var errorContent = await response.GetStringAsync();
                return new LanguageDetectionResult
                {
                    IsSuccessful = false,
                    HttpStatusCode = (int)response.ResponseMessage.StatusCode,
                    ErrorMessage = $"HTTP {response.ResponseMessage.StatusCode}: {errorContent}",
                    ErrorCode = ExtractErrorCode(errorContent)
                };
            }

            var apiResponse = await response.GetJsonAsync<ApiCompletionResponse>();

            if (apiResponse?.Choices == null || apiResponse.Choices.Length == 0)
            {
                return new LanguageDetectionResult
                {
                    IsSuccessful = false,
                    ErrorMessage = $"API response contains no choices. Full response: {JsonSerializer.Serialize(apiResponse)}"
                };
            }

            var firstChoice = apiResponse.Choices[0];
            if (firstChoice?.Message?.Content == null || string.IsNullOrWhiteSpace(firstChoice.Message.Content))
            {
                return new LanguageDetectionResult
                {
                    IsSuccessful = false,
                    ErrorMessage = $"API response choice contains no valid content. Full response: {JsonSerializer.Serialize(apiResponse)}"
                };
            }

            try
            {
                var responseContent = firstChoice.Message.Content.Trim();
                var jsonResponse = JsonSerializer.Deserialize<LanguageDetectionResult>(responseContent, JsonOptions.CaseInsensitive);

                if (jsonResponse != null)
                {
                    jsonResponse.IsSuccessful = true;
                    return jsonResponse;
                }

                return new LanguageDetectionResult
                {
                    IsSuccessful = false,
                    ErrorMessage = "Failed to deserialize language detection response"
                };
            }
            catch (JsonException jsonEx)
            {
                return new LanguageDetectionResult
                {
                    IsSuccessful = false,
                    ErrorMessage = $"Invalid JSON response: {jsonEx.Message}"
                };
            }
        }
        catch (FlurlHttpException ex)
        {
            var failure = GetTransportFailureDetails(ex);
            return new LanguageDetectionResult
            {
                IsSuccessful = false,
                HttpStatusCode = failure.HttpStatusCode,
                ErrorMessage = $"Exception during language detection: {ex.Message}",
                ErrorCode = failure.ErrorCode
            };
        }
        catch (TaskCanceledException ex)
        {
            return new LanguageDetectionResult
            {
                IsSuccessful = false,
                HttpStatusCode = null,
                ErrorMessage = $"Exception during language detection: {ex.Message}",
                ErrorCode = "timeout"
            };
        }
    }
}
