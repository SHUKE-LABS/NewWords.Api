using System.Linq.Expressions;
using Api.Framework;
using Api.Framework.Helper;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class EmailVerificationServiceTests
{
    private const int UserId = 7;
    private const string RawToken = "raw-token-for-test";
    private static readonly DateTimeOffset CurrentTime = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IRepositoryBase<EmailVerificationToken>> _tokenRepository = new();
    private readonly Mock<IEmailSender> _emailSender = new();
    private readonly FixedTimeProvider _timeProvider = new(CurrentTime);
    private readonly User _user = new()
    {
        Id = UserId,
        Email = "Alice@Example.com",
        NativeLanguage = "en-US",
        CurrentLearningLanguage = "zh-CN",
        CreatedAt = 1_699_000_000,
    };

    public EmailVerificationServiceTests()
    {
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(),
                It.IsAny<string?>()))
            .ReturnsAsync(_user);
        _tokenRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>(),
                It.IsAny<Expression<Func<EmailVerificationToken, object>>?>(),
                It.IsAny<bool>()))
            .ReturnsAsync([]);
        _tokenRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<EmailVerificationToken>()))
            .ReturnsAsync(true);
        _emailSender
            .Setup(sender => sender.SendAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task SendVerificationEmail_StoresHashedTokenAndSendsLink()
    {
        EmailVerificationToken? insertedToken = null;
        string? textBody = null;
        string? htmlBody = null;
        _tokenRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<EmailVerificationToken>()))
            .Callback<EmailVerificationToken>(token => insertedToken = token)
            .ReturnsAsync(true);
        _emailSender
            .Setup(sender => sender.SendAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, string, string, string, CancellationToken>(
                (_, _, html, text, _) =>
                {
                    htmlBody = html;
                    textBody = text;
                })
            .Returns(Task.CompletedTask);

        var service = CreateService();

        await service.SendVerificationEmailAsync(UserId);

        insertedToken.Should().NotBeNull();
        textBody.Should().StartWith("Verify your NewWords email: ");
        var link = textBody![(textBody.IndexOf("https://", StringComparison.Ordinal))..];
        var rawToken = link[(link.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..];
        rawToken.Should().NotBeNullOrWhiteSpace();
        insertedToken!.TokenHash.Should().Be(CommonHelper.CalculateSha256Hash(rawToken));
        insertedToken.TokenHash.Should().NotBe(rawToken);
        insertedToken.Email.Should().Be("alice@example.com");
        insertedToken.CreatedAt.Should().Be(CurrentTime.ToUnixTimeSeconds());
        insertedToken.ExpiresAt.Should().Be(CurrentTime.ToUnixTimeSeconds() + 24 * 60 * 60);
        htmlBody.Should().Contain("https://api.example.test/Account/VerifyEmail?token=");
        _emailSender.Verify(sender => sender.SendAsync(
            "Alice@Example.com",
            "Verify your NewWords email",
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task VerifyEmail_ConsumesTokenAndSetsUserFlag()
    {
        var storedToken = new EmailVerificationToken
        {
            Id = 12,
            UserId = UserId,
            Email = "alice@example.com",
            TokenHash = CommonHelper.CalculateSha256Hash(RawToken),
            CreatedAt = CurrentTime.ToUnixTimeSeconds() - 60,
            ExpiresAt = CurrentTime.ToUnixTimeSeconds() + 60,
        };
        _tokenRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>(),
                It.IsAny<string?>()))
            .ReturnsAsync(storedToken);

        EmailVerificationToken? consumedToken = null;
        Expression<Func<EmailVerificationToken, bool>>? consumePredicate = null;
        _tokenRepository
            .Setup(repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, EmailVerificationToken>>>(),
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>()
            ))
            .Callback<Expression<Func<EmailVerificationToken, EmailVerificationToken>>,
                Expression<Func<EmailVerificationToken, bool>>>((update, predicate) =>
                {
                    consumedToken = update.Compile()(storedToken);
                    consumePredicate = predicate;
                })
            .ReturnsAsync(1);

        User? updatedUser = null;
        _userRepository
            .Setup(repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(),
                It.IsAny<Expression<Func<User, bool>>>()
            ))
            .Callback<Expression<Func<User, User>>, Expression<Func<User, bool>>>((update, _) =>
                updatedUser = update.Compile()(new User()))
            .ReturnsAsync(1);

        var service = CreateService();

        await service.VerifyEmailAsync(RawToken);

        consumedToken.Should().NotBeNull();
        consumedToken!.ConsumedAt.Should().Be(CurrentTime.ToUnixTimeSeconds());
        consumePredicate.Should().NotBeNull();
        consumePredicate!.Compile()(storedToken).Should().BeTrue();
        updatedUser.Should().NotBeNull();
        updatedUser!.EmailVerified.Should().Be(1);
        updatedUser.UpdatedAt.Should().Be(CurrentTime.ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("expired")]
    [InlineData("consumed")]
    public async Task VerifyEmail_InvalidToken_IsHandledWithoutUpdatingUser(string scenario)
    {
        EmailVerificationToken? storedToken = scenario switch
        {
            "expired" => new EmailVerificationToken
            {
                Id = 12,
                UserId = UserId,
                Email = "alice@example.com",
                TokenHash = CommonHelper.CalculateSha256Hash(RawToken),
                CreatedAt = CurrentTime.ToUnixTimeSeconds() - 100,
                ExpiresAt = CurrentTime.ToUnixTimeSeconds(),
            },
            "consumed" => new EmailVerificationToken
            {
                Id = 12,
                UserId = UserId,
                Email = "alice@example.com",
                TokenHash = CommonHelper.CalculateSha256Hash(RawToken),
                CreatedAt = CurrentTime.ToUnixTimeSeconds() - 100,
                ExpiresAt = CurrentTime.ToUnixTimeSeconds() + 100,
                ConsumedAt = CurrentTime.ToUnixTimeSeconds() - 1,
            },
            _ => null,
        };
        _tokenRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>(),
                It.IsAny<string?>()))
            .ReturnsAsync(storedToken);

        var service = CreateService();

        var act = () => service.VerifyEmailAsync(RawToken);

        await act.Should().ThrowAsync<BusinessException>();
        _tokenRepository.Verify(repository => repository.UpdateAsync(
            It.IsAny<Expression<Func<EmailVerificationToken, EmailVerificationToken>>>(),
            It.IsAny<Expression<Func<EmailVerificationToken, bool>>>()), Times.Never);
        _userRepository.Verify(repository => repository.UpdateAsync(
            It.IsAny<Expression<Func<User, User>>>(),
            It.IsAny<Expression<Func<User, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task VerifyEmail_WhenConditionalConsumeLosesRace_IsHandledWithoutSettingFlag()
    {
        var storedToken = new EmailVerificationToken
        {
            Id = 12,
            UserId = UserId,
            Email = "alice@example.com",
            TokenHash = CommonHelper.CalculateSha256Hash(RawToken),
            CreatedAt = CurrentTime.ToUnixTimeSeconds() - 60,
            ExpiresAt = CurrentTime.ToUnixTimeSeconds() + 60,
        };
        _tokenRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>(),
                It.IsAny<string?>()))
            .ReturnsAsync(storedToken);
        _tokenRepository
            .Setup(repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, EmailVerificationToken>>>(),
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>()
            ))
            .ReturnsAsync(0);

        var service = CreateService();

        var act = () => service.VerifyEmailAsync(RawToken);

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("The email verification link is invalid or expired.");
        _userRepository.Verify(repository => repository.UpdateAsync(
            It.IsAny<Expression<Func<User, User>>>(),
            It.IsAny<Expression<Func<User, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task SendVerificationEmail_FourthSendWithinAnHour_IsRateLimited()
    {
        _tokenRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<EmailVerificationToken, bool>>>(),
                It.IsAny<Expression<Func<EmailVerificationToken, object>>?>(),
                It.IsAny<bool>()))
            .ReturnsAsync([
                new EmailVerificationToken { CreatedAt = CurrentTime.ToUnixTimeSeconds() - 10 },
                new EmailVerificationToken { CreatedAt = CurrentTime.ToUnixTimeSeconds() - 20 },
                new EmailVerificationToken { CreatedAt = CurrentTime.ToUnixTimeSeconds() - 30 },
            ]);

        var service = CreateService();

        var act = () => service.SendVerificationEmailAsync(UserId);

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("Too many verification emails. Please try again later.");
        _emailSender.Verify(sender => sender.SendAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _tokenRepository.Verify(repository => repository.InsertAsync(It.IsAny<EmailVerificationToken>()), Times.Never);
    }

    private EmailVerificationService CreateService()
    {
        return new EmailVerificationService(
            _userRepository.Object,
            _tokenRepository.Object,
            _emailSender.Object,
            Options.Create(new EmailVerificationOptions
            {
                ApiKey = "test-api-key",
                FromAddress = "noreply@example.test",
                FromName = "NewWords",
                VerificationUrl = "https://api.example.test/Account/VerifyEmail",
            }),
            _timeProvider);
    }

    private sealed class FixedTimeProvider(DateTimeOffset currentTime) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return currentTime;
        }
    }
}
