using System.Linq.Expressions;
using Api.Framework;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppleAuthServiceTests
{
    private const string RelayEmail = "abc123@privaterelay.appleid.com";

    private readonly Mock<IAppleIdTokenVerifier> _verifier = new();
    private readonly Mock<IAppleSignInClient> _appleSignInClient = new(MockBehavior.Strict);
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IRepositoryBase<UserExternalLogin>> _externalLoginRepository = new();
    private readonly List<User> _users = [];
    private readonly List<UserExternalLogin> _externalLogins = [];

    public AppleAuthServiceTests()
    {
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((Expression<Func<User, bool>> predicate, string? _) =>
                _users.FirstOrDefault(predicate.Compile()));
        _userRepository
            .Setup(repository => repository.GetByIdAsync(It.IsAny<long>()))
            .ReturnsAsync((long userId) => _users.FirstOrDefault(user => user.Id == userId));
        _userRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
            .Callback<User>(user => _users.Add(user))
            .ReturnsAsync(99);

        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((Expression<Func<UserExternalLogin, bool>> predicate, string? _) =>
                _externalLogins.FirstOrDefault(predicate.Compile()));
        _externalLoginRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()))
            .Callback<UserExternalLogin>(login => _externalLogins.Add(login))
            .ReturnsAsync(true);
        _externalLoginRepository
            .Setup(repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<UserExternalLogin, UserExternalLogin>>>(),
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>()));
    }

    private AppleAuthService CreateService()
    {
        return new AppleAuthService(
            _verifier.Object,
            _appleSignInClient.Object,
            _userRepository.Object,
            _externalLoginRepository.Object,
            NullLogger<AppleAuthService>.Instance);
    }

    private void GivenToken(
        string subject = "apple-subject",
        string? email = "person@example.com",
        bool emailVerified = true,
        bool isPrivateEmail = false)
    {
        _verifier
            .Setup(verifier => verifier.VerifyAsync("identity-token"))
            .ReturnsAsync(new AppleIdTokenPayload(subject, email, emailVerified, isPrivateEmail));
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_SameSubjectTwice_ReturnsSameUser()
    {
        GivenToken();

        var first = await CreateService().ResolveOrCreateUserAsync("identity-token", null);
        var second = await CreateService().ResolveOrCreateUserAsync(
            "identity-token",
            null,
            "en",
            "en");

        second.Should().BeSameAs(first);
        _users.Should().ContainSingle();
        _externalLogins.Should().ContainSingle();
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_VerifiedNonRelayEmail_LinksExistingVerifiedUser()
    {
        var existingUser = new User
        {
            Id = 7,
            Email = "person@example.com",
            EmailVerified = 1,
            NativeLanguage = "zh-CN",
            CurrentLearningLanguage = "en",
        };
        _users.Add(existingUser);
        GivenToken(email: "PERSON@example.com");

        var result = await CreateService().ResolveOrCreateUserAsync("identity-token", null);

        result.Should().BeSameAs(existingUser);
        existingUser.LanguageSetupCompleted.Should().BeFalse();
        _externalLogins.Should().ContainSingle(login =>
            login.UserId == existingUser.Id &&
            login.Provider == AppleAuthService.Provider &&
            login.ProviderSubject == "apple-subject");
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_NewRelayEmail_CreatesNewUserAndSucceeds()
    {
        GivenToken(email: RelayEmail, isPrivateEmail: true);

        var result = await CreateService().ResolveOrCreateUserAsync("identity-token", null);

        result.Email.Should().Be(RelayEmail);
        result.EmailVerified.Should().Be(1);
        result.LanguageSetupCompleted.Should().BeFalse();
        _externalLogins.Should().ContainSingle(login => login.UserId == 99);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_ExplicitEqualPair_CreatesCompletedUser()
    {
        GivenToken(email: RelayEmail, isPrivateEmail: true);

        var result = await CreateService().ResolveOrCreateUserAsync(
            "identity-token",
            null,
            "en",
            "en");

        result.LanguageSetupCompleted.Should().BeTrue();
        result.NativeLanguage.Should().Be("en");
        result.CurrentLearningLanguage.Should().Be("en");
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_RelayEmailAlreadyUsed_RefusesWithoutWrites()
    {
        _users.Add(new User { Id = 7, Email = RelayEmail, EmailVerified = 1 });
        GivenToken(email: RelayEmail, isPrivateEmail: true);

        var act = () => CreateService().ResolveOrCreateUserAsync("identity-token", null);

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("*already used by another account*");
        _externalLogins.Should().BeEmpty();
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_MissingEmail_RefusesWithoutWrites()
    {
        GivenToken(email: null);

        var act = () => CreateService().ResolveOrCreateUserAsync("identity-token", null);

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("The sign-in ID token did not provide an email address.");
        _externalLogins.Should().BeEmpty();
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_UnverifiedExistingEmail_RefusesWithoutWrites()
    {
        _users.Add(new User { Id = 7, Email = "person@example.com", EmailVerified = 0 });
        GivenToken(email: "person@example.com", emailVerified: true);

        var act = () => CreateService().ResolveOrCreateUserAsync("identity-token", null);

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("*already used by another account*");
        _externalLogins.Should().BeEmpty();
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_AuthorizationCode_PersistsRefreshToken()
    {
        GivenToken();
        _appleSignInClient
            .Setup(client => client.ExchangeAuthorizationCodeAsync("authorization-code"))
            .ReturnsAsync("refresh-token");

        await CreateService().ResolveOrCreateUserAsync("identity-token", "authorization-code");

        _externalLogins.Should().ContainSingle(login => login.RefreshToken == "refresh-token");
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_ExistingLinkWithNewCode_UpdatesRefreshToken()
    {
        var existingUser = new User { Id = 7, Email = "person@example.com", EmailVerified = 1 };
        _users.Add(existingUser);
        _externalLogins.Add(new UserExternalLogin
        {
            Id = 3,
            UserId = existingUser.Id,
            Provider = AppleAuthService.Provider,
            ProviderSubject = "apple-subject",
            RefreshToken = "old-refresh-token",
        });
        GivenToken();
        _appleSignInClient
            .Setup(client => client.ExchangeAuthorizationCodeAsync("authorization-code"))
            .ReturnsAsync("new-refresh-token");
        _externalLoginRepository
            .Setup(repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<UserExternalLogin, UserExternalLogin>>>(),
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>()));

        var result = await CreateService().ResolveOrCreateUserAsync(
            "identity-token",
            "authorization-code");

        result.Should().BeSameAs(existingUser);
        _externalLogins.Single().RefreshToken.Should().Be("new-refresh-token");
        _externalLoginRepository.Verify(
            repository => repository.UpdateAsync(
                It.IsAny<Expression<Func<UserExternalLogin, UserExternalLogin>>>(),
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>()),
            Times.Once);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_CodeExchangeFailure_StillCreatesUserWithoutToken()
    {
        GivenToken();
        _appleSignInClient
            .Setup(client => client.ExchangeAuthorizationCodeAsync("authorization-code"))
            .ThrowsAsync(new HttpRequestException("Apple unavailable"));

        var result = await CreateService().ResolveOrCreateUserAsync(
            "identity-token",
            "authorization-code");

        result.Id.Should().Be(99);
        _externalLogins.Should().ContainSingle(login => login.RefreshToken == null);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_InvalidToken_DoesNotWriteOrExchangeCode()
    {
        _verifier
            .Setup(verifier => verifier.VerifyAsync("invalid-token"))
            .ThrowsAsync(new NewWords.Api.Exceptions.BusinessException(
                "Invalid or expired sign-in ID token"));

        var act = () => CreateService().ResolveOrCreateUserAsync(
            "invalid-token",
            "authorization-code");

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("Invalid or expired sign-in ID token");
        _users.Should().BeEmpty();
        _externalLogins.Should().BeEmpty();
        _appleSignInClient.Verify(
            client => client.ExchangeAuthorizationCodeAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task IsTokenLinkedToUserAsync_MatchesAppleSubjectOnly()
    {
        _externalLogins.Add(new UserExternalLogin
        {
            UserId = 7,
            Provider = AppleAuthService.Provider,
            ProviderSubject = "apple-subject",
        });
        GivenToken();

        var result = await CreateService().IsTokenLinkedToUserAsync(7, "identity-token");

        result.Should().BeTrue();
    }
}
