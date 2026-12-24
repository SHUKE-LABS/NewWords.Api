using System.Security.Cryptography;
using Api.Framework.Helper;
using NewWords.Api.Exceptions;

namespace NewWords.Api.Services;

/// <summary>
/// Random tokens for single-use links sent by email. Only <see cref="Hash"/> of a token is stored.
/// </summary>
internal static class EmailLinkToken
{
    private const int ByteCount = 32;

    public static string Create()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(ByteCount))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string Hash(string token)
    {
        return CommonHelper.CalculateSha256Hash(token);
    }

    /// <param name="url">The absolute URL that receives the token.</param>
    /// <param name="settingName">The setting to name in the error when <paramref name="url"/> is not usable.</param>
    /// <param name="token">The raw token.</param>
    public static string BuildLink(string url, string settingName, string token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new BusinessException($"Email is not configured with an absolute {settingName}.");
        }

        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return $"{url}{separator}token={Uri.EscapeDataString(token)}";
    }

    public static string NormalizeEmail(string email)
    {
        return email.Trim().ToLowerInvariant();
    }
}
