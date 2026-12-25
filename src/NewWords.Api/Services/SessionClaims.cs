using System.Globalization;
using System.Security.Claims;
using Api.Framework.Helper;
using NewWords.Api.Entities;

namespace NewWords.Api.Services;

/// <summary>
/// The claims of a user's JWT, including the session version that must match
/// <see cref="User.SessionVersion"/> for the JWT to be accepted.
/// </summary>
public static class SessionClaims
{
    public const string VersionClaimType = "session_version";

    // JWTs issued before the claim existed belong to version 0.
    private const string VersionWithoutClaim = "0";

    public static Claim[] Create(User user) =>
    [
        .. TokenHelper.ClaimsGenerator(user.Id, user.Id.ToString(), user.Email),
        new Claim(VersionClaimType, FormatVersion(user)),
    ];

    /// <summary>
    /// Compares the text, so a malformed version never matches.
    /// </summary>
    public static bool IsCurrent(ClaimsPrincipal principal, User user) =>
        (principal.FindFirstValue(VersionClaimType) ?? VersionWithoutClaim) == FormatVersion(user);

    private static string FormatVersion(User user) =>
        user.SessionVersion.ToString(CultureInfo.InvariantCulture);
}
