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

    public static Claim[] Create(User user) => Create(user.Id, user.Email, FormatVersion(user));

    /// <summary>
    /// The claims for a new JWT that continues the session of an authenticated principal. The version
    /// is the principal's, not the user's current one: a refresh that runs during a password reset
    /// must not turn an ended session into a valid one.
    /// </summary>
    public static Claim[] Renew(ClaimsPrincipal principal) => Create(
        int.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture),
        principal.FindFirstValue(ClaimTypes.Email)!,
        GetVersion(principal));

    /// <summary>
    /// Compares the text, so a malformed version never matches.
    /// </summary>
    public static bool IsCurrent(ClaimsPrincipal principal, User user) =>
        GetVersion(principal) == FormatVersion(user);

    private static Claim[] Create(int userId, string email, string version) =>
    [
        .. TokenHelper.ClaimsGenerator(userId, userId.ToString(), email),
        new Claim(VersionClaimType, version),
    ];

    private static string GetVersion(ClaimsPrincipal principal) =>
        principal.FindFirstValue(VersionClaimType) ?? VersionWithoutClaim;

    private static string FormatVersion(User user) =>
        user.SessionVersion.ToString(CultureInfo.InvariantCulture);
}
