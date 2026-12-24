namespace LLM.Models;

public sealed class StructuredExplanationResponse
{
    public string? Headword { get; set; }

    public string? Ipa { get; set; }

    public StructuredExplanationHeadings? Headings { get; set; }

    public List<StructuredExplanationMeaning>? Meanings { get; set; }

    public List<StructuredExplanationExample>? Examples { get; set; }

    public List<StructuredExplanationRelated>? Related { get; set; }

    public List<StructuredExplanationRun>? Culture { get; set; }
}

public sealed class StructuredExplanationHeadings
{
    public string? Meanings { get; set; }

    public string? Examples { get; set; }

    public string? Related { get; set; }

    public string? Culture { get; set; }
}

public sealed class StructuredExplanationMeaning
{
    public string? Title { get; set; }

    public List<StructuredExplanationRun>? Explanation { get; set; }
}

public sealed class StructuredExplanationRun
{
    public string? Text { get; set; }

    public bool Speak { get; set; }
}

public sealed class StructuredExplanationExample
{
    public string? Sentence { get; set; }

    public string? Translation { get; set; }
}

public sealed class StructuredExplanationRelated
{
    public string? Term { get; set; }

    public List<StructuredExplanationRun>? Note { get; set; }

    public string? Example { get; set; }
}
