using System.Text.Encodings.Web;
using Api.Framework;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;
using SqlSugar;

namespace NewWords.Api.Services;

public class PasswordResetService(
    ISqlSugarClient db,
    IUserRepository userRepository,
    IRepositoryBase<PasswordResetToken> tokenRepository,
    IRepositoryBase<UserExternalLogin> externalLoginRepository,
    IEmailSender emailSender,
    IPasswordResetRateLimiter requestRateLimiter,
    IFailedLoginRateLimiter failedLoginRateLimiter,
    IOptions<EmailVerificationOptions> options,
    TimeProvider timeProvider,
    ILogger<PasswordResetService> logger) : IPasswordResetService
{
    private const long TokenLifetimeSeconds = 60 * 60;

    /// <summary>Returns why <paramref name="password"/> is not accepted, or null when it is.</summary>
    public static string? FindPasswordProblem(string? password)
    {
        return string.IsNullOrWhiteSpace(password) || password.Length < AuthConstants.MinPasswordLength
            ? $"The password needs at least {AuthConstants.MinPasswordLength} characters."
            : null;
    }

    public async Task RequestAsync(string email, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetByEmailAsync(EmailLinkToken.NormalizeEmail(email));
        if (user == null || user.DeletedAt != null || !requestRateLimiter.TryAcquire(user.Id))
        {
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(user.PasswordHash))
            {
                await SendSignInMethodAsync(user, cancellationToken);
            }
            else
            {
                await SendResetLinkAsync(user, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            // An error in the answer would reveal that the address has an account.
            logger.LogError(exception, "Could not send a password reset mail to user {UserId}", user.Id);
        }
    }

    public Task EnsureValidTokenAsync(string token)
    {
        return FindValidTokenAsync(token);
    }

    public async Task ResetAsync(string token, string password)
    {
        var passwordProblem = FindPasswordProblem(password);
        if (passwordProblem != null)
        {
            throw new BusinessException(passwordProblem);
        }

        var storedToken = await FindValidTokenAsync(token);
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11);
        var now = Now();

        // Either update can change no row when another request used the token or deleted the account.
        // Throwing rolls back both.
        await TransactionHelper.ExecuteInTransactionAsync(db, async () =>
        {
            var consumedRows = await tokenRepository.UpdateAsync(
                _ => new PasswordResetToken { ConsumedAt = now },
                candidate => candidate.Id == storedToken.Id &&
                             candidate.ConsumedAt == null &&
                             candidate.InvalidatedAt == null &&
                             candidate.ExpiresAt > now);
            if (consumedRows != 1)
            {
                throw InvalidToken();
            }

            var updatedUsers = await userRepository.UpdateAsync(
                user => new User
                {
                    PasswordHash = passwordHash,
                    EmailVerified = 1,
                    SessionVersion = user.SessionVersion + 1,
                    UpdatedAt = now,
                },
                candidate => candidate.Id == storedToken.UserId && candidate.DeletedAt == null);
            if (updatedUsers != 1)
            {
                throw InvalidToken();
            }
        }, logger);

        failedLoginRateLimiter.Clear(storedToken.UserId);
    }

    private async Task SendResetLinkAsync(User user, CancellationToken cancellationToken)
    {
        var token = EmailLinkToken.Create();
        var link = EmailLinkToken.BuildLink(
            options.Value.PasswordResetUrl, nameof(EmailVerificationOptions.PasswordResetUrl), token);
        var now = Now();
        var tokenId = await tokenRepository.InsertReturnIdentityAsync(new PasswordResetToken
        {
            UserId = user.Id,
            Email = EmailLinkToken.NormalizeEmail(user.Email),
            TokenHash = EmailLinkToken.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + TokenLifetimeSeconds,
        });

        const string Note = "The link works once, for 1 hour. If you did not ask for it, ignore this message.";
        await emailSender.SendAsync(
            user.Email,
            "Reset your NewWords password",
            $"<p>Set a new NewWords password by clicking <a href=\"{HtmlEncoder.Default.Encode(link)}\">this link</a>.</p><p>{Note}</p>",
            $"Set a new NewWords password: {link}\n\n{Note}",
            cancellationToken);

        // Only after sending, so that an older link still works when the new one was not sent.
        // Comparing IDs leaves one valid link when two requests run at the same time.
        await tokenRepository.UpdateAsync(
            _ => new PasswordResetToken { InvalidatedAt = now },
            candidate => candidate.UserId == user.Id &&
                         candidate.Id < tokenId &&
                         candidate.ConsumedAt == null &&
                         candidate.InvalidatedAt == null);
    }

    private async Task SendSignInMethodAsync(User user, CancellationToken cancellationToken)
    {
        var logins = await externalLoginRepository.GetListAsync(login => login.UserId == user.Id);
        var methods = string.Join(" or ", logins.Select(login => ProviderName(login.Provider)).Distinct().Order());
        if (methods.Length == 0)
        {
            throw new InvalidOperationException("The account has neither a password nor an external login.");
        }

        var text = $"Your NewWords account has no password. Sign in with {methods} instead.";
        await emailSender.SendAsync(
            user.Email,
            "How to sign in to NewWords",
            $"<p>{HtmlEncoder.Default.Encode(text)}</p>",
            text,
            cancellationToken);
    }

    private async Task<PasswordResetToken> FindValidTokenAsync(string token)
    {
        var tokenHash = EmailLinkToken.Hash(token);
        var storedToken = await tokenRepository.GetFirstOrDefaultAsync(
            candidate => candidate.TokenHash == tokenHash);
        if (storedToken == null || storedToken.ConsumedAt != null ||
            storedToken.InvalidatedAt != null || storedToken.ExpiresAt <= Now())
        {
            throw InvalidToken();
        }

        var user = await userRepository.GetFirstOrDefaultAsync(
            candidate => candidate.Id == storedToken.UserId && candidate.DeletedAt == null);
        if (user == null || EmailLinkToken.NormalizeEmail(user.Email) != storedToken.Email)
        {
            throw InvalidToken();
        }

        return storedToken;
    }

    private long Now()
    {
        return timeProvider.GetUtcNow().ToUnixTimeSeconds();
    }

    private static string ProviderName(string provider)
    {
        return provider switch
        {
            GoogleAuthService.Provider => "Google",
            AppleAuthService.Provider => "Apple",
            _ => provider,
        };
    }

    private static BusinessException InvalidToken()
    {
        return new BusinessException(
            "This password reset link is invalid or expired. Please ask for a new one in the app.");
    }
}
