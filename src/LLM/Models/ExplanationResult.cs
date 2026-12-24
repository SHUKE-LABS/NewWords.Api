using System.Text.Json.Serialization;

namespace LLM.Models;

/// <summary>
/// Represents the result of an explanation attempt.
/// </summary>
public class ExplanationResult
{
    public bool IsSuccess { get; set; }
    public string? Markdown { get; set; }
    public string? ModelName { get; set; }
    public int? HttpStatusCode { get; set; } // To store the status code on failure
    public string? ErrorMessage { get; set; }

    internal string? ErrorCode { get; set; }

    /// <summary>
    /// The provider Markdown before annotation removal. It is server-only and must never be
    /// serialized as part of an API response.
    /// </summary>
    [JsonIgnore]
    public string? AnnotatedMarkdown { get; set; }

    /// <summary>
    /// Ranges derived from AnnotatedMarkdown in the clean Markdown.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<SpeechRange>? SpeechRanges { get; set; }
}
