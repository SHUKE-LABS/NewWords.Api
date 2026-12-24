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
/// Parses and canonicalizes server-only [[...]] speech markers without making
/// language-specific assumptions. String indexes and StringBuilder lengths are UTF-16
/// code-unit offsets.
/// </summary>
public static class SpeechAnnotationParser
{
    private const string MarkerStartToken = "[[";
    private const string TargetToken = "target";
    private const string EndToken = "]]";

    public static SpeechAnnotationResult Normalize(string markdown)
    {
        markdown ??= string.Empty;

        var cleanMarkdown = new StringBuilder(markdown.Length);
        var persistedSource = new StringBuilder(markdown.Length);
        var ranges = new List<SpeechRange>();
        var index = 0;

        while (index < markdown.Length)
        {
            if (markdown.AsSpan(index).StartsWith(MarkerStartToken, StringComparison.Ordinal))
            {
                var contentStart = index + MarkerStartToken.Length;
                var nestedMarkerIndex = markdown.IndexOf(MarkerStartToken, contentStart, StringComparison.Ordinal);
                var closeIndex = markdown.IndexOf(EndToken, contentStart, StringComparison.Ordinal);

                if (nestedMarkerIndex >= 0 &&
                    (closeIndex < 0 || nestedMarkerIndex < closeIndex))
                {
                    var invalidContent = RemoveTargetPrefix(markdown[contentStart..nestedMarkerIndex]);
                    AppendWithoutAnnotationTokens(cleanMarkdown, invalidContent);
                    AppendWithoutAnnotationTokens(persistedSource, invalidContent);
                    index = nestedMarkerIndex;
                    continue;
                }

                if (closeIndex < 0)
                {
                    var invalidContent = RemoveTargetPrefix(markdown[contentStart..]);
                    AppendWithoutAnnotationTokens(cleanMarkdown, invalidContent);
                    AppendWithoutAnnotationTokens(persistedSource, invalidContent);
                    break;
                }

                var content = RemoveTargetPrefix(markdown[contentStart..closeIndex]);
                if (string.IsNullOrWhiteSpace(content))
                {
                    AppendWithoutAnnotationTokens(cleanMarkdown, content);
                    AppendWithoutAnnotationTokens(persistedSource, content);
                }
                else
                {
                    var start = cleanMarkdown.Length;
                    cleanMarkdown.Append(content);
                    persistedSource
                        .Append(MarkerStartToken)
                        .Append(TargetToken)
                        .Append(':')
                        .Append(content)
                        .Append(EndToken);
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
                index += EndToken.Length;
                continue;
            }

            cleanMarkdown.Append(markdown[index]);
            persistedSource.Append(markdown[index]);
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

        return new SpeechAnnotationResult
        {
            CleanMarkdown = cleanText,
            PersistedSource = persistedSource.ToString(),
            SpeechRanges = ranges,
            IsRecoverable = true
        };
    }

    private static string RemoveTargetPrefix(string text)
    {
        return text[GetContentStart(text)..];
    }

    private static int GetContentStart(string text)
    {
        var contentStart = 0;
        while (contentStart < text.Length && char.IsWhiteSpace(text[contentStart]))
        {
            contentStart++;
        }

        if (text.AsSpan(contentStart).StartsWith(TargetToken, StringComparison.Ordinal))
        {
            contentStart += TargetToken.Length;
            while (contentStart < text.Length && char.IsWhiteSpace(text[contentStart]))
            {
                contentStart++;
            }
        }

        if (contentStart < text.Length &&
            (text[contentStart] == ':' || text[contentStart] == '=' || text[contentStart] == '：'))
        {
            contentStart++;
            while (contentStart < text.Length && char.IsWhiteSpace(text[contentStart]))
            {
                contentStart++;
            }
        }

        return contentStart;
    }

    private static void AppendWithoutAnnotationTokens(StringBuilder builder, string text)
    {
        var index = 0;
        while (index < text.Length)
        {
            if (text.AsSpan(index).StartsWith(MarkerStartToken, StringComparison.Ordinal))
            {
                index += MarkerStartToken.Length;
                index += GetContentStart(text[index..]);
                continue;
            }

            if (text.AsSpan(index).StartsWith(EndToken, StringComparison.Ordinal))
            {
                index += EndToken.Length;
                continue;
            }

            builder.Append(text[index]);
            index++;
        }
    }
}
