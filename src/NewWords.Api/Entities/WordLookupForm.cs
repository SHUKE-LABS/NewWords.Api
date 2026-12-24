using SqlSugar;

namespace NewWords.Api.Entities;

/// <summary>
/// A looked-up form that the model corrected to another word, for one language pair.
/// </summary>
[SugarTable("WordLookupForm")]
[SugarIndex(
    "UQ_WordLookupForm_Form_Languages",
    nameof(Form),
    OrderByType.Asc,
    nameof(LearningLanguage),
    OrderByType.Asc,
    nameof(ExplanationLanguage),
    OrderByType.Asc,
    true)]
public class WordLookupForm
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public long Id { get; set; }

    /// <summary>The normalized text the user looked up, for example <c>applw</c>.</summary>
    [SugarColumn(IsNullable = false, Length = 255)]
    public string Form { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false, Length = 20)]
    public string LearningLanguage { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false, Length = 20)]
    public string ExplanationLanguage { get; set; } = string.Empty;

    /// <summary>The canonical word in WordCollection that the model resolved the form to.</summary>
    [SugarColumn(IsNullable = false)]
    public long WordCollectionId { get; set; }

    /// <summary>Unix timestamp when this mapping was created.</summary>
    [SugarColumn(IsNullable = false)]
    public long CreatedAt { get; set; }

    /// <summary>Unix timestamp when this mapping last changed its word.</summary>
    [SugarColumn(IsNullable = false)]
    public long UpdatedAt { get; set; }
}
