using System.Text;

namespace LLM.Models;

/// <summary>
/// Clean Markdown and speech ranges derived from a model's annotated Markdown.
/// </summary>
public sealed class SpeechAnnotationResult
{
    public string CleanMarkdown { get; init; } = string.Empty;

    public string PersistedSource { get; init; } = string.Empty;

    public IReadOnlyList<SpeechRange> SpeechRanges { get; init; } = Array.Empty<SpeechRange>();

    public bool IsRecoverable { get; init; }
}

/// <summary>
/// Parses the server-only [[target:...]] convention without making language-specific
/// assumptions. String indexes and StringBuilder lengths are UTF-16 code-unit offsets.
/// </summary>
public static class SpeechAnnotationParser
{
    private const string StartToken = "[[target:";
    private const string EndToken = "]]";

    public static SpeechAnnotationResult Normalize(string markdown)
    {
        markdown ??= string.Empty;

        var cleanMarkdown = new StringBuilder(markdown.Length);
        var ranges = new List<SpeechRange>();
        var malformed = false;
        var index = 0;

        while (index < markdown.Length)
        {
            if (markdown.AsSpan(index).StartsWith(StartToken, StringComparison.Ordinal))
            {
                var contentStart = index + StartToken.Length;
                var closeIndex = markdown.IndexOf(EndToken, contentStart, StringComparison.Ordinal);
                if (closeIndex < 0)
                {
                    malformed = true;
                    AppendWithoutAnnotationTokens(cleanMarkdown, markdown[contentStart..]);
                    break;
                }

                var content = markdown[contentStart..closeIndex];
                if (string.IsNullOrWhiteSpace(content) ||
                    content.Contains(StartToken, StringComparison.Ordinal) ||
                    content.Contains(EndToken, StringComparison.Ordinal))
                {
                    malformed = true;
                    AppendWithoutAnnotationTokens(cleanMarkdown, content);
                }
                else
                {
                    var start = cleanMarkdown.Length;
                    cleanMarkdown.Append(content);
                    ranges.Add(new SpeechRange
                    {
                        Start = start,
                        End = cleanMarkdown.Length
                    });
                }

                index = closeIndex + EndToken.Length;
                continue;
            }

            if (markdown.AsSpan(index).StartsWith(EndToken, StringComparison.Ordinal))
            {
                malformed = true;
                index += EndToken.Length;
                continue;
            }

            cleanMarkdown.Append(markdown[index]);
            index++;
        }

        var cleanText = cleanMarkdown.ToString();
        var recoverable = !string.IsNullOrWhiteSpace(cleanText);
        if (!recoverable)
        {
            return new SpeechAnnotationResult
            {
                CleanMarkdown = string.Empty,
                PersistedSource = string.Empty,
                IsRecoverable = false
            };
        }

        if (malformed)
        {
            return new SpeechAnnotationResult
            {
                CleanMarkdown = cleanText,
                PersistedSource = cleanText,
                IsRecoverable = true
            };
        }

        return new SpeechAnnotationResult
        {
            CleanMarkdown = cleanText,
            PersistedSource = markdown,
            SpeechRanges = ranges,
            IsRecoverable = true
        };
    }

    private static void AppendWithoutAnnotationTokens(StringBuilder builder, string text)
    {
        builder.Append(text
            .Replace(StartToken, string.Empty, StringComparison.Ordinal)
            .Replace(EndToken, string.Empty, StringComparison.Ordinal));
    }
}
