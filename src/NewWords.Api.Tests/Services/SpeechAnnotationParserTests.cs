using System.Text.Json;
using FluentAssertions;
using LLM.Models;
using NewWords.Api.Entities;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class SpeechAnnotationParserTests
{
    [Fact]
    public void Normalize_AnnotatesOnlyTheLearningLanguageSpan()
    {
        var result = SpeechAnnotationParser.Normalize(
            "French [[target:pain]] means bread. English pain means suffering.");

        result.IsRecoverable.Should().BeTrue();
        result.CleanMarkdown.Should().Be("French pain means bread. English pain means suffering.");
        result.SpeechRanges.Should().ContainSingle();
        result.SpeechRanges[0].Start.Should().Be(7);
        result.SpeechRanges[0].End.Should().Be(11);
    }

    [Fact]
    public void Normalize_ComputesRangesOnCleanMarkdownUsingUtf16Offsets()
    {
        var result = SpeechAnnotationParser.Normalize(
            "😀\n[[target:été]] / [[target:你]]\n[[target:Read this.]]");

        result.CleanMarkdown.Should().Be("😀\nété / 你\nRead this.");
        result.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal((3, 6), (9, 10), (11, 21));
    }

    [Fact]
    public void Normalize_PreservesFormattingOutsideTheAnnotation()
    {
        var result = SpeechAnnotationParser.Normalize("**[[target:pain]]**");

        result.CleanMarkdown.Should().Be("**pain**");
        result.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal((2, 6));
    }

    [Theory]
    [InlineData("[[target=a b]]", "a b")]
    [InlineData("[[target a b]]", "a b")]
    [InlineData("[[target：a b]]", "a b")]
    [InlineData("[[target“a b”]]", "“a b”")]
    [InlineData("[[targetLa casa]]", "La casa")]
    [InlineData("[[a b]]", "a b")]
    [InlineData("[[ word]]", "word")]
    [InlineData("[[ target: word]]", "word")]
    public void Normalize_RecognizesMarkerVariantsAndCanonicalizesPersistedSource(
        string input,
        string expected)
    {
        var result = SpeechAnnotationParser.Normalize(input);

        result.IsRecoverable.Should().BeTrue();
        result.CleanMarkdown.Should().Be(expected);
        result.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal((0, expected.Length));
        result.PersistedSource.Should().Be($"[[target:{expected}]]");

        var normalizedPersistedSource = SpeechAnnotationParser.Normalize(result.PersistedSource);
        normalizedPersistedSource.CleanMarkdown.Should().Be(result.CleanMarkdown);
        normalizedPersistedSource.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal(result.SpeechRanges.Select(range => (range.Start, range.End)));
        normalizedPersistedSource.PersistedSource.Should().Be(result.PersistedSource);
    }

    [Fact]
    public void Normalize_PreservesTargetWordInsideMarkerContent()
    {
        var result = SpeechAnnotationParser.Normalize("[[target:target audience]]");

        result.CleanMarkdown.Should().Be("target audience");
        result.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal((0, "target audience".Length));
        result.PersistedSource.Should().Be("[[target:target audience]]");
    }

    [Theory]
    [InlineData(
        "[[target:broken [[target:first]] and [[target:second]]",
        "broken first and second")]
    [InlineData(
        "[[target:first]] and [[target:broken [[target:second]]",
        "first and broken second")]
    [InlineData(
        "[[target:first]] and [[target:second]] [[target:broken",
        "first and second broken")]
    public void Normalize_PreservesValidRangesAroundUnclosedMarkers(string input, string expected)
    {
        var result = SpeechAnnotationParser.Normalize(input);

        result.IsRecoverable.Should().BeTrue();
        result.CleanMarkdown.Should().Be(expected);
        result.SpeechRanges
            .Select(range => result.CleanMarkdown[range.Start..range.End])
            .Should()
            .Equal("first", "second");
        result.CleanMarkdown.Should().NotContain("[[");
        result.CleanMarkdown.Should().NotContain("]]", "clean text should not contain closing marker syntax");

        var normalizedPersistedSource = SpeechAnnotationParser.Normalize(result.PersistedSource);
        normalizedPersistedSource.CleanMarkdown.Should().Be(result.CleanMarkdown);
        normalizedPersistedSource.SpeechRanges
            .Select(range => (range.Start, range.End))
            .Should()
            .Equal(result.SpeechRanges.Select(range => (range.Start, range.End)));
    }

    [Fact]
    public void Normalize_PreservesInnerRangeWhenOuterMarkerIsNested()
    {
        var result = SpeechAnnotationParser.Normalize("Text [[target:[[target:word]]]]");

        result.CleanMarkdown.Should().Be("Text word");
        result.SpeechRanges.Select(range => (range.Start, range.End))
            .Should()
            .Equal((5, 9));
        result.CleanMarkdown.Should().NotContain("[[");
        result.CleanMarkdown.Should().NotContain("]]", "clean text should not contain closing marker syntax");
        result.PersistedSource.Should().Be("Text [[target:word]]");
    }

    [Theory]
    [InlineData("Text [[target:broken", "Text broken")]
    [InlineData("Text [[target=broken", "Text broken")]
    [InlineData("Text ]] remains", "Text  remains")]
    public void Normalize_RecoversMalformedAnnotationsWithoutMarkers(string input, string expected)
    {
        var result = SpeechAnnotationParser.Normalize(input);

        result.IsRecoverable.Should().BeTrue();
        result.CleanMarkdown.Should().Be(expected);
        result.SpeechRanges.Should().BeEmpty();
        result.PersistedSource.Should().Be(expected);
        result.CleanMarkdown.Should().NotContain("[[target:");
        result.CleanMarkdown.Should().NotContain("]]");
    }

    [Fact]
    public void Normalize_RejectsEmptyAnnotationWhenNoCleanTextRemains()
    {
        var result = SpeechAnnotationParser.Normalize("[[target:]]");

        result.IsRecoverable.Should().BeFalse();
        result.CleanMarkdown.Should().BeEmpty();
        result.SpeechRanges.Should().BeEmpty();
    }

    [Fact]
    public void SpeechRangeSerializationUsesAdditiveLowerCamelCaseFields()
    {
        var json = JsonSerializer.Serialize(new { speechRanges = new[] { new SpeechRange { Start = 7, End = 11 } } });

        json.Should().Be("{\"speechRanges\":[{\"start\":7,\"end\":11}]}");
    }

    [Fact]
    public void WordExplanationSerializationDoesNotExposeTheAnnotatedSource()
    {
        var explanation = new WordExplanation
        {
            MarkdownExplanation = "**pain**",
            AnnotatedMarkdownExplanation = "**[[target:pain]]**",
            SpeechRanges = new[] { new SpeechRange { Start = 2, End = 6 } }
        };

        var json = JsonSerializer.Serialize(explanation);

        json.Should().Contain("\"speechRanges\":[{\"start\":2,\"end\":6}]");
        json.Should().NotContain(nameof(WordExplanation.AnnotatedMarkdownExplanation));
        json.Should().NotContain("[[target:");

        var legacyClient = JsonSerializer.Deserialize<LegacyWordExplanation>(json);
        legacyClient.Should().NotBeNull();
        legacyClient!.MarkdownExplanation.Should().Be("**pain**");
    }

    [Fact]
    public void ExplanationResultSerializationDoesNotExposeTheAnnotatedSource()
    {
        var result = new ExplanationResult
        {
            Markdown = "pain",
            AnnotatedMarkdown = "[[target:pain]]"
        };

        var json = JsonSerializer.Serialize(result);

        json.Should().NotContain(nameof(ExplanationResult.AnnotatedMarkdown));
        json.Should().NotContain("[[target:");
    }

    private sealed class LegacyWordExplanation
    {
        public string MarkdownExplanation { get; set; } = string.Empty;
    }
}
