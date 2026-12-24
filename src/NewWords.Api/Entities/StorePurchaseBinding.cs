using SqlSugar;

namespace NewWords.Api.Entities;

/// <summary>
/// The account that first successfully verifies a store purchase identity.
/// </summary>
[SugarTable("StorePurchaseBinding")]
[SugarIndex(
    "UQ_StorePurchaseBinding_Store_OriginalTransactionId",
    nameof(Store),
    OrderByType.Asc,
    nameof(OriginalTransactionId),
    OrderByType.Asc,
    true)]
public class StorePurchaseBinding
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public long Id { get; set; }

    /// <summary>Identifies the store namespace, for example <c>appstore</c>.</summary>
    [SugarColumn(IsNullable = false, Length = 32)]
    public string Store { get; set; } = string.Empty;

    /// <summary>The store's original transaction identity.</summary>
    [SugarColumn(IsNullable = false, Length = 255)]
    public string OriginalTransactionId { get; set; } = string.Empty;

    /// <summary>The account that owns this purchase identity.</summary>
    [SugarColumn(IsNullable = false)]
    public int UserId { get; set; }

    /// <summary>Unix timestamp when this binding was created.</summary>
    [SugarColumn(IsNullable = false)]
    public long CreatedAt { get; set; }
}
