using SqlSugar;

namespace NewWords.Api.Entities;

/// <summary>
/// A single-use password-reset token. Only the hash is persisted; the raw token is sent to the
/// user's email address and is never stored by the API.
/// </summary>
[SugarTable("PasswordResetToken")]
public class PasswordResetToken
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public long Id { get; set; }

    public int UserId { get; set; }

    [SugarColumn(IsNullable = false, Length = 200)]
    public string Email { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false, Length = 64)]
    public string TokenHash { get; set; } = string.Empty;

    [SugarColumn(IsNullable = false)]
    public long CreatedAt { get; set; }

    [SugarColumn(IsNullable = false)]
    public long ExpiresAt { get; set; }

    [SugarColumn(IsNullable = true)]
    public long? ConsumedAt { get; set; }

    /// <summary>Set when a newer link replaced this one.</summary>
    [SugarColumn(IsNullable = true)]
    public long? InvalidatedAt { get; set; }
}
