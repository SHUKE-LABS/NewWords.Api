namespace NewWords.Api.Models;

/// <summary>
/// Settings of the background rewrite of old explanations. See appsettings.json.
/// </summary>
public class ExplanationRewriteOptions
{
    public const string SectionName = "ExplanationRewrite";

    public bool Enabled { get; set; }
    public DateTimeOffset? CutoffUtc { get; set; }
    public int MaxParallel { get; set; } = 2;
    public int MaxPerDay { get; set; } = 1000;
}
