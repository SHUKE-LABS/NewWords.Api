using System.Linq.Expressions;
using Api.Framework;
using FluentAssertions;
using Google.Apis.Auth;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class GoogleAuthServiceTests
{
    private readonly Mock<IGoogleIdTokenVerifier> _verifier = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IRepositoryBase<UserExternalLogin>> _externalLoginRepository = new();

    private GoogleAuthService CreateService()
    {
        return new GoogleAuthService(
            _verifier.Object,
            _userRepository.Object,
            _externalLoginRepository.Object);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_InvalidToken_DoesNotWrite()
    {
        _verifier
            .Setup(verifier => verifier.VerifyAsync("invalid-token"))
            .ThrowsAsync(new NewWords.Api.Exceptions.BusinessException("Invalid or expired sign-in ID token"));

        var act = () => CreateService().ResolveOrCreateUserAsync("invalid-token");

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("Invalid or expired sign-in ID token");
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
        _externalLoginRepository.Verify(
            repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_ExistingSubject_ReturnsLinkedUserWithoutWrites()
    {
        var linkedUser = new User
        {
            Id = 42,
            Email = "linked@example.com",
            NativeLanguage = "en",
            CurrentLearningLanguage = "en",
        };
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("google-subject", linkedUser.Email, true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync(new UserExternalLogin
            {
                Id = 3,
                UserId = linkedUser.Id,
                Provider = GoogleAuthService.Provider,
                ProviderSubject = "google-subject",
            });
        _userRepository.Setup(repository => repository.GetByIdAsync(linkedUser.Id))
            .ReturnsAsync(linkedUser);

        var result = await CreateService().ResolveOrCreateUserAsync("valid-token", "en", "en");

        result.Should().BeSameAs(linkedUser);
        linkedUser.LanguageSetupCompleted.Should().BeFalse();
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
        _externalLoginRepository.Verify(
            repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_VerifiedEmailLinksVerifiedExistingUser()
    {
        var existingUser = new User
        {
            Id = 7,
            Email = "existing@example.com",
            EmailVerified = 1,
            NativeLanguage = "zh-CN",
            CurrentLearningLanguage = "en",
        };
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("google-subject", existingUser.Email, true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.Is<Expression<Func<User, bool>>>(predicate => predicate.Compile()(existingUser)), null))
            .ReturnsAsync(existingUser);
        _externalLoginRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()))
            .ReturnsAsync(true);

        var result = await CreateService().ResolveOrCreateUserAsync("valid-token");

        result.Should().BeSameAs(existingUser);
        existingUser.LanguageSetupCompleted.Should().BeFalse();
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
        _externalLoginRepository.Verify(
            repository => repository.InsertAsync(It.Is<UserExternalLogin>(login =>
                login.UserId == existingUser.Id &&
                login.Provider == GoogleAuthService.Provider &&
                login.ProviderSubject == "google-subject")),
            Times.Once);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_ExistingUnverifiedEmail_ReturnsHandledErrorWithoutWrites()
    {
        var existingUser = new User
        {
            Id = 8,
            Email = "existing@example.com",
            EmailVerified = 0,
        };
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("google-subject", existingUser.Email, true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.Is<Expression<Func<User, bool>>>(predicate => !predicate.Compile()(existingUser)), null))
            .ReturnsAsync((User?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.Is<Expression<Func<User, bool>>>(predicate => predicate.Compile()(existingUser)), null))
            .ReturnsAsync(existingUser);

        var act = () => CreateService().ResolveOrCreateUserAsync("valid-token");

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("*verify your email in Settings*");
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Never);
        _externalLoginRepository.Verify(
            repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()), Times.Never);
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_NewIdentity_CreatesPasswordlessUserWithLanguagesAndLink()
    {
        User? insertedUser = null;
        UserExternalLogin? insertedLogin = null;
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("new-subject", "new@example.com", true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((User?)null);
        _userRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
            .Callback<User>(user => insertedUser = user)
            .ReturnsAsync(99);
        _externalLoginRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()))
            .Callback<UserExternalLogin>(login => insertedLogin = login)
            .ReturnsAsync(true);

        var result = await CreateService().ResolveOrCreateUserAsync("valid-token");

        result.Id.Should().Be(99);
        insertedUser.Should().NotBeNull();
        insertedUser!.Email.Should().Be("new@example.com");
        insertedUser.PasswordHash.Should().BeEmpty();
        insertedUser.EmailVerified.Should().Be(1);
        insertedUser.NativeLanguage.Should().Be("en");
        insertedUser.CurrentLearningLanguage.Should().Be("en");
        insertedUser.LanguageSetupCompleted.Should().BeFalse();
        insertedLogin.Should().NotBeNull();
        insertedLogin!.UserId.Should().Be(99);
        insertedLogin.Provider.Should().Be(GoogleAuthService.Provider);
        insertedLogin.ProviderSubject.Should().Be("new-subject");
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_ExplicitEqualPair_CreatesCompletedUser()
    {
        User? insertedUser = null;
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("new-subject", "new@example.com", true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((User?)null);
        _userRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
            .Callback<User>(user => insertedUser = user)
            .ReturnsAsync(99);
        _externalLoginRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()))
            .ReturnsAsync(true);

        await CreateService().ResolveOrCreateUserAsync("valid-token", "en", "en");

        insertedUser.Should().NotBeNull();
        insertedUser!.NativeLanguage.Should().Be("en");
        insertedUser.CurrentLearningLanguage.Should().Be("en");
        insertedUser.LanguageSetupCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_PartialPairKeepsPerFieldDefaultAndRemainsIncomplete()
    {
        User? insertedUser = null;
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("new-subject", "new@example.com", true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((User?)null);
        _userRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
            .Callback<User>(user => insertedUser = user)
            .ReturnsAsync(99);
        _externalLoginRepository
            .Setup(repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()))
            .ReturnsAsync(true);

        await CreateService().ResolveOrCreateUserAsync("valid-token", "zh-CN", null);

        insertedUser.Should().NotBeNull();
        insertedUser!.NativeLanguage.Should().Be("zh-CN");
        insertedUser.CurrentLearningLanguage.Should().Be("en");
        insertedUser.LanguageSetupCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task ResolveOrCreateUserAsync_DuplicateEmailInsert_ReturnsHandledErrorWithoutLink()
    {
        _verifier.Setup(verifier => verifier.VerifyAsync("valid-token"))
            .ReturnsAsync(Payload("new-subject", "new@example.com", true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync((UserExternalLogin?)null);
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((User?)null);
        _userRepository
            .Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
            .ThrowsAsync(new Exception("Duplicate entry 'new@example.com' for key 'Email'"));

        var act = () => CreateService().ResolveOrCreateUserAsync("valid-token");

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("*verify your email in Settings*");
        _userRepository.Verify(
            repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()), Times.Once);
        _externalLoginRepository.Verify(
            repository => repository.InsertAsync(It.IsAny<UserExternalLogin>()), Times.Never);
    }

    [Fact]
    public async Task IsTokenLinkedToUserAsync_MatchesSubject()
    {
        _verifier.Setup(verifier => verifier.VerifyAsync("fresh-token"))
            .ReturnsAsync(Payload("google-subject", "user@example.com", true));
        _externalLoginRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync(new UserExternalLogin { UserId = 42 });

        var result = await CreateService().IsTokenLinkedToUserAsync(42, "fresh-token");

        result.Should().BeTrue();
    }

    [Fact]
    public async Task GoogleIdTokenVerifier_EmptyToken_ReturnsHandledError()
    {
        var verifier = new GoogleIdTokenVerifier(
            Options.Create(new NewWords.Api.Models.GoogleOAuthConfig { ClientId = "client-id" }));

        var act = () => verifier.VerifyAsync(" ");

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("Invalid or expired sign-in ID token");
    }

    private static GoogleJsonWebSignature.Payload Payload(string subject, string email, bool emailVerified)
    {
        return new GoogleJsonWebSignature.Payload
        {
            Subject = subject,
            Email = email,
            EmailVerified = emailVerified,
        };
    }
}
