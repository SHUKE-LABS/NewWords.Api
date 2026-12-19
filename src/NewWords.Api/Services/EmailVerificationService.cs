using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Api.Framework;
using Api.Framework.Helper;
using Microsoft.Extensions.Options;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public class EmailVerificationService(
    IUserRepository userRepository,
    IRepositoryBase<EmailVerificationToken> tokenRepository,
    IEmailSender emailSender,
    IOptions<EmailVerificationOptions> options,
    TimeProvider timeProvider) : IEmailVerificationService
{
    private const int MaxSendsPerHour = 3;
    private const long RateLimitWindowSeconds = 60 * 60;
    private const long TokenLifetimeSeconds = 24 * 60 * 60;
    private const int TokenByteCount = 32;

    private readonly EmailVerificationOptions _options = options.Value;

    public async Task SendVerificationEmailAsync(int userId, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetFirstOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.DeletedAt == null);
        if (user == null)
        {
            throw new BusinessException("User not found.");
        }

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            throw new BusinessException("An email address is required for verification.");
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var recentTokens = await tokenRepository.GetListAsync(
            token => token.UserId == userId && token.CreatedAt > now - RateLimitWindowSeconds);
        if (recentTokens.Count >= MaxSendsPerHour)
        {
            throw new BusinessException("Too many verification emails. Please try again later.");
        }

        var token = Base64Url(RandomNumberGenerator.GetBytes(TokenByteCount));
        var verificationLink = BuildVerificationLink(token);
        var escapedLink = HtmlEncoder.Default.Encode(verificationLink);
        var subject = "Verify your NewWords email";
        var htmlBody = $"<p>Verify your NewWords email by clicking <a href=\"{escapedLink}\">this link</a>.</p>";
        var textBody = $"Verify your NewWords email: {verificationLink}";

        await emailSender.SendAsync(user.Email, subject, htmlBody, textBody, cancellationToken);

        await tokenRepository.InsertAsync(new EmailVerificationToken
        {
            UserId = user.Id,
            Email = NormalizeEmail(user.Email),
            TokenHash = HashToken(token),
            CreatedAt = now,
            ExpiresAt = now + TokenLifetimeSeconds,
        });
    }

    public async Task VerifyEmailAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw InvalidToken();
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var storedToken = await tokenRepository.GetFirstOrDefaultAsync(
            candidate => candidate.TokenHash == HashToken(token));
        if (storedToken == null || storedToken.ConsumedAt != null ||
            storedToken.InvalidatedAt != null || storedToken.ExpiresAt <= now)
        {
            throw InvalidToken();
        }

        var user = await userRepository.GetFirstOrDefaultAsync(
            candidate => candidate.Id == storedToken.UserId && candidate.DeletedAt == null);
        if (user == null ||
            !string.Equals(
                NormalizeEmail(user.Email),
                NormalizeEmail(storedToken.Email),
                StringComparison.Ordinal))
        {
            throw InvalidToken();
        }

        var consumedRows = await tokenRepository.UpdateAsync(
            _ => new EmailVerificationToken { ConsumedAt = now },
            candidate => candidate.Id == storedToken.Id &&
                         candidate.ConsumedAt == null &&
                         candidate.InvalidatedAt == null &&
                         candidate.ExpiresAt > now);
        if (consumedRows != 1)
        {
            throw InvalidToken();
        }

        await userRepository.UpdateAsync(
            _ => new User { EmailVerified = 1, UpdatedAt = now },
            candidate => candidate.Id == user.Id && candidate.DeletedAt == null);
    }

    private string BuildVerificationLink(string token)
    {
        if (!Uri.TryCreate(_options.VerificationUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
        {
            throw new BusinessException(
                "Email verification is not configured with an absolute VerificationUrl.");
        }

        var separator = string.IsNullOrEmpty(baseUri.Query) ? "?" : "&";
        return $"{_options.VerificationUrl}{separator}token={Uri.EscapeDataString(token)}";
    }

    private static BusinessException InvalidToken()
    {
        return new BusinessException("The email verification link is invalid or expired.");
    }

    private static string NormalizeEmail(string email)
    {
        return email.Trim().ToLowerInvariant();
    }

    private static string HashToken(string token)
    {
        return CommonHelper.CalculateSha256Hash(token);
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
