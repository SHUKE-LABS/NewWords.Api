using SqlSugar;

namespace NewWords.Api.Entities;

/// <summary>
/// An identity supplied by an external login provider and linked to a NewWords user.
/// </summary>
[SugarTable("UserExternalLogin")]
public class UserExternalLogin
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public long Id { get; set; }

    [SugarColumn(IsNullable = false)]
    public int UserId { get; set; }

    [SugarColumn(IsNullable = false, Length = 20)]
    public string Provider { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false, Length = 255)]
    public string ProviderSubject { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false)]
    public long CreatedAt { get; set; }

    /// <summary>
    /// Reserved for a future provider that requires revocation on account deletion.
    /// Google login does not populate this field.
    /// </summary>
    [SugarColumn(IsNullable = true, Length = 512)]
    public string? RefreshToken { get; set; }
}
