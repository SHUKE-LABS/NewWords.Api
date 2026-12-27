namespace NewWords.Api.Models.DTOs.Account;

/// <summary>
/// The first password of an account that has none, confirmed by an ID token of its linked Google or
/// Apple account. A class, not a record: MVC logs action arguments with ToString, and a record would
/// put the password and the token in the log.
/// </summary>
public class SetPasswordRequest
{
    public string? NewPassword { get; set; }

    /// <summary>The provider that issued <see cref="IdToken"/>: "google" or "apple".</summary>
    public string? Provider { get; set; }

    public string? IdToken { get; set; }
}
