using System.Text.Json.Serialization;

namespace LLM.Models;

public class ApiCompletionResponse
{
    public Choice[] Choices { get; set; } = [];
}

public class Choice
{
    public Message Message { get; set; } = new();

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; set; }
}

public class Message
{
    public string? Content { get; set; }

    public string? Refusal { get; set; }
}
