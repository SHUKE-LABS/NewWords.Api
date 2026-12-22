using System.Text.Json.Serialization;

namespace LLM.Models;

/// <summary>
/// A half-open UTF-16 range in the clean explanation Markdown.
/// </summary>
public sealed class SpeechRange
{
    [JsonPropertyName("start")]
    public int Start { get; init; }

    [JsonPropertyName("end")]
    public int End { get; init; }
}
