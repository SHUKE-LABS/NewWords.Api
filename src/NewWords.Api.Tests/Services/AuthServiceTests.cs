using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Api.Framework.Helper;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Models.DTOs.Auth;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class AuthServiceTests
    {
        private readonly Mock<IUserRepository> _userRepoMock = new();
        private readonly Mock<IGoogleAuthService> _googleAuthServiceMock = new();
        private readonly Mock<IAppleAuthService> _appleAuthServiceMock = new();

        private static readonly JwtConfig JwtConfig = new()
        {
            // HmacSha256 requires a key of at least 256 bits (32 bytes).
            SymmetricSecurityKey = "unit-test-symmetric-security-key-0123456789",
            Issuer = "unit-tests",
            TokenExpiresInDays = 1,
        };

        private AuthService CreateService() => new(
            _userRepoMock.Object,
            _googleAuthServiceMock.Object,
            _appleAuthServiceMock.Object,
            new PasswordVerificationService(_userRepoMock.Object),
            new FailedLoginRateLimiter(new ConfigurationBuilder().Build(), TimeProvider.System));

        private static User LegacyUser(string email, string password, string salt)
        {
            return new User
            {
                Id = 42,
                Email = email,
                Salt = salt,
                PasswordHash = CommonHelper.CalculateSha256Hash(password + salt),
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            };
        }

        private void SetupLookup(User? user)
        {
            _userRepoMock.Setup(r => r.GetByEmailAsync(It.IsAny<string>())).ReturnsAsync(user);
            _userRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<User, bool>>>(), null))
                .ReturnsAsync(user);
        }

        // Finds the user only by the stored email, so a lookup with any other value misses.
        private void SetupLookupByStoredEmail(User user)
        {
            _userRepoMock.Setup(r => r.GetByEmailAsync(It.IsAny<string>()))
                .ReturnsAsync((string email) => email == user.Email ? user : null);
            _userRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<User, bool>>>(), null))
                .ReturnsAsync((Expression<Func<User, bool>> predicate, string? _) =>
                    predicate.Compile()(user) ? user : null);
        }

        [Fact]
        public async Task RegisterAsync_StoresBcryptHash()
        {
            User? inserted = null;
            _userRepoMock.Setup(r => r.GetByEmailAsync(It.IsAny<string>())).ReturnsAsync((User?)null);
            _userRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<User>()))
                .Callback<User>(u => inserted = u)
                .ReturnsAsync(1);

            var service = CreateService();
            var request = new RegisterRequest
            {
                Email = "New@Example.com",
                Password = "correct horse battery staple",
                NativeLanguage = "en-US",
                LearningLanguage = "zh-CN",
            };

            var session = await service.RegisterAsync(request, JwtConfig);

            inserted.Should().NotBeNull();
            inserted!.PasswordHash.Should().StartWith("$2");
            BCrypt.Net.BCrypt.Verify(request.Password, inserted.PasswordHash).Should().BeTrue();
            inserted.LanguageSetupCompleted.Should().BeTrue();
            session.LanguageSetupCompleted.Should().BeTrue();
        }

        [Fact]
        public async Task LoginAsync_BcryptUser_CorrectPassword_Succeeds()
        {
            const string password = "s3cret-pass";
            var user = new User
            {
                Id = 7,
                Email = "bob@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11),
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            };
            SetupLookup(user);

            var service = CreateService();
            var session = await service.LoginAsync(
                new LoginRequest { Email = user.Email, Password = password }, JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            _userRepoMock.Verify(r => r.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()), Times.Never);
        }

        [Fact]
        public async Task LoginAsync_BcryptUser_WrongPassword_Throws()
        {
            var user = new User
            {
                Id = 7,
                Email = "bob@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("right", workFactor: 11),
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            };
            SetupLookup(user);

            var service = CreateService();
            var act = () => service.LoginAsync(
                new LoginRequest { Email = user.Email, Password = "wrong" }, JwtConfig);

            await act.Should().ThrowAsync<Exception>()
                .WithMessage("Username or Password is incorrect");
            _userRepoMock.Verify(r => r.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()), Times.Never);
        }

        [Fact]
        public async Task LoginAsync_LegacyUser_CorrectPassword_UpgradesToBcrypt()
        {
            const string password = "legacy-pass";
            var user = LegacyUser("alice@example.com", password, "some-salt");
            SetupLookup(user);
            User? updated = null;
            _userRepoMock.Setup(r => r.UpdateAsync(
                    It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()))
                .Callback((Expression<Func<User, User>> set, Expression<Func<User, bool>> _) =>
                    updated = set.Compile()(user))
                .ReturnsAsync(1);

            var service = CreateService();
            var session = await service.LoginAsync(
                new LoginRequest { Email = user.Email, Password = password }, JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            // Rehashed and persisted.
            _userRepoMock.Verify(r => r.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()), Times.Once);
            updated.Should().NotBeNull();
            updated!.PasswordHash.Should().StartWith("$2");
            BCrypt.Net.BCrypt.Verify(password, updated.PasswordHash).Should().BeTrue();
            // The session-carrying instance is the upgraded one.
            user.PasswordHash.Should().StartWith("$2");
        }

        [Fact]
        public async Task LoginAsync_LegacyUser_WrongPassword_Throws_NoUpgrade()
        {
            var user = LegacyUser("alice@example.com", "legacy-pass", "some-salt");
            SetupLookup(user);

            var service = CreateService();
            var act = () => service.LoginAsync(
                new LoginRequest { Email = user.Email, Password = "wrong" }, JwtConfig);

            await act.Should().ThrowAsync<Exception>()
                .WithMessage("Username or Password is incorrect");
            _userRepoMock.Verify(r => r.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()), Times.Never);
        }

        [Fact]
        public async Task LoginAsync_PaddedMixedCaseEmail_ReturnsStoredAccountSession()
        {
            const string password = "s3cret-pass";
            var user = new User
            {
                Id = 7,
                Email = "user@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11),
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            };
            SetupLookupByStoredEmail(user);

            var session = await CreateService().LoginAsync(
                new LoginRequest { Email = " User@Example.com ", Password = password }, JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            session.UserId.Should().Be(user.Id);
            session.Email.Should().Be("user@example.com");
        }

        [Theory]
        [InlineData(" pass ", " pass ", true)]
        [InlineData(" pass ", "pass", false)]
        [InlineData("pass", " pass", false)]
        [InlineData("pass", "pass ", false)]
        public async Task LoginAsync_ComparesPasswordWithoutTrimming(
            string storedPassword, string submittedPassword, bool succeeds)
        {
            var user = new User
            {
                Id = 7,
                Email = "user@example.com",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(storedPassword, workFactor: 11),
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            };
            SetupLookupByStoredEmail(user);

            var service = CreateService();
            var act = () => service.LoginAsync(
                new LoginRequest { Email = user.Email, Password = submittedPassword }, JwtConfig);

            if (succeeds)
            {
                (await act()).UserId.Should().Be(user.Id);
            }
            else
            {
                await act.Should().ThrowAsync<Exception>()
                    .WithMessage("Username or Password is incorrect");
            }
        }

        [Fact]
        public async Task LoginAsync_AfterHardDeletion_ThrowsUserNotFound()
        {
            SetupLookup(null);

            var service = CreateService();
            var act = () => service.LoginAsync(
                new LoginRequest { Email = "deleted@example.com", Password = "password" }, JwtConfig);

            await act.Should().ThrowAsync<Exception>().WithMessage("User not found");
        }

        [Fact]
        public async Task RegisterAsync_AllowsEmailAfterHardDeletion()
        {
            _userRepoMock.Setup(repository => repository.GetByEmailAsync("deleted@example.com"))
                .ReturnsAsync((User?)null);
            _userRepoMock.Setup(repository => repository.InsertReturnIdentityAsync(It.IsAny<User>()))
                .ReturnsAsync(1);

            var request = new RegisterRequest
            {
                Email = "deleted@example.com",
                Password = "new-password",
                NativeLanguage = "en-US",
                LearningLanguage = "zh-CN"
            };

            var session = await CreateService().RegisterAsync(request, JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            _userRepoMock.Verify(repository => repository.InsertReturnIdentityAsync(
                It.Is<User>(user => user.Email == "deleted@example.com")), Times.Once);
        }

        [Fact]
        public async Task GoogleLoginAsync_UsesLanguageFallbackAndReturnsIncompleteSession()
        {
            var user = new User
            {
                Id = 19,
                Email = "google@example.com",
                NativeLanguage = "en",
                CurrentLearningLanguage = "en",
            };
            _googleAuthServiceMock
                .Setup(service => service.ResolveOrCreateUserAsync("google-token", null, null))
                .ReturnsAsync(user);

            var session = await CreateService().GoogleLoginAsync(
                new GoogleLoginRequest { IdToken = "google-token" },
                JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            session.UserId.Should().Be(user.Id);
            session.Email.Should().Be(user.Email);
            session.NativeLanguage.Should().Be("en");
            session.CurrentLearningLanguage.Should().Be("en");
            session.LanguageSetupCompleted.Should().BeFalse();
        }

        [Fact]
        public async Task GoogleLoginAsync_ExplicitEqualPairReturnsCompletedSession()
        {
            var user = new User
            {
                Id = 19,
                Email = "google@example.com",
                NativeLanguage = "en",
                CurrentLearningLanguage = "en",
                LanguageSetupCompleted = true,
            };
            _googleAuthServiceMock
                .Setup(service => service.ResolveOrCreateUserAsync("google-token", "en", "en"))
                .ReturnsAsync(user);

            var session = await CreateService().GoogleLoginAsync(
                new GoogleLoginRequest
                {
                    IdToken = "google-token",
                    NativeLanguage = "en",
                    LearningLanguage = "en",
                },
                JwtConfig);

            session.LanguageSetupCompleted.Should().BeTrue();
        }

        [Fact]
        public async Task AppleLoginAsync_ResolvesAppleUserAndReturnsFullSession()
        {
            var user = new User
            {
                Id = 23,
                Email = "apple@example.com",
                NativeLanguage = "en",
                CurrentLearningLanguage = "en",
            };
            _appleAuthServiceMock
                .Setup(service => service.ResolveOrCreateUserAsync(
                    "apple-token",
                    "authorization-code",
                    null,
                    null))
                .ReturnsAsync(user);

            var session = await CreateService().AppleLoginAsync(
                new AppleLoginRequest
                {
                    IdToken = "apple-token",
                    AuthorizationCode = "authorization-code",
                },
                JwtConfig);

            session.Token.Should().NotBeNullOrWhiteSpace();
            session.UserId.Should().Be(user.Id);
            session.Email.Should().Be(user.Email);
            session.NativeLanguage.Should().Be("en");
            session.CurrentLearningLanguage.Should().Be("en");
            session.LanguageSetupCompleted.Should().BeFalse();
        }

        [Fact]
        public async Task AppleLoginAsync_ExplicitPairReturnsCompletedSession()
        {
            var user = new User
            {
                Id = 23,
                Email = "apple@example.com",
                NativeLanguage = "zh-CN",
                CurrentLearningLanguage = "en",
                LanguageSetupCompleted = true,
            };
            _appleAuthServiceMock
                .Setup(service => service.ResolveOrCreateUserAsync(
                    "apple-token",
                    "authorization-code",
                    "zh-CN",
                    "en"))
                .ReturnsAsync(user);

            var session = await CreateService().AppleLoginAsync(
                new AppleLoginRequest
                {
                    IdToken = "apple-token",
                    AuthorizationCode = "authorization-code",
                    NativeLanguage = "zh-CN",
                    LearningLanguage = "en",
                },
                JwtConfig);

            session.LanguageSetupCompleted.Should().BeTrue();
        }
    }
}
