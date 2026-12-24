using System.Linq.Expressions;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Models.DTOs.Auth;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public sealed class AuthServiceFailedLoginLimitTests
{
    private const string RightPassword = "right";
    private const string WrongPassword = "wrong";

    private static readonly JwtConfig JwtConfig = new()
    {
        SymmetricSecurityKey = "unit-test-symmetric-security-key-0123456789",
        Issuer = "unit-tests",
        TokenExpiresInDays = 1,
    };

    private readonly User _alice = CreateUser(1, "alice@example.com");
    private readonly User _bob = CreateUser(2, "bob@example.com");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
    private readonly Mock<IGoogleAuthService> _googleAuth = new();
    private readonly Mock<IAppleAuthService> _appleAuth = new();
    private readonly CountingPasswordVerifier _verifier = new();

    [Fact]
    public async Task EleventhAttempt_IsBlockedWithoutCheckingTheRightPassword()
    {
        var service = CreateService();
        await FailLoginsAsync(service, _alice, 10);

        await AssertBlockedAsync(service, _alice);

        _verifier.Checks.Should().Be(10);
    }

    [Fact]
    public async Task Login_WorksAgain_WhenTheOldestFailureIsMoreThanAnHourOld()
    {
        var service = CreateService();
        await FailLoginsAsync(service, _alice, 1);
        _clock.Advance(TimeSpan.FromMinutes(30));
        await FailLoginsAsync(service, _alice, 9);

        _clock.Advance(TimeSpan.FromMinutes(29));
        await AssertBlockedAsync(service, _alice);

        _clock.Advance(TimeSpan.FromMinutes(2));
        (await LoginAsync(service, _alice, RightPassword)).UserId.Should().Be(_alice.Id);
    }

    [Fact]
    public async Task SuccessfulLogin_ClearsTheCount()
    {
        var service = CreateService();
        await FailLoginsAsync(service, _alice, 9);
        await LoginAsync(service, _alice, RightPassword);
        await FailLoginsAsync(service, _alice, 9);

        (await LoginAsync(service, _alice, RightPassword)).UserId.Should().Be(_alice.Id);
    }

    [Fact]
    public async Task Failures_DoNotAffectAnotherAccount()
    {
        var service = CreateService();
        await FailLoginsAsync(service, _alice, 10);
        await AssertBlockedAsync(service, _alice);

        (await LoginAsync(service, _bob, RightPassword)).UserId.Should().Be(_bob.Id);
    }

    [Fact]
    public async Task ParallelWrongAttempts_CheckAtMostTenPasswords()
    {
        const int attempts = 20;
        var service = CreateService();
        // No check finishes until all attempts have started, so none can see another's result.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _verifier.Release = release.Task;
        using var start = new Barrier(attempts);

        var logins = await Task.WhenAll(Enumerable.Range(0, attempts).Select(_ => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait();
                return LoginAsync(service, _alice, WrongPassword);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));
        release.SetResult();

        var errorCodes = new List<int>();
        foreach (var login in logins)
        {
            var failure = await FluentActions.Awaiting(() => login).Should().ThrowAsync<BusinessException>();
            errorCodes.Add(failure.Which.ErrorCode);
        }

        _verifier.Checks.Should().Be(10);
        errorCodes.Count(code => code == AuthConstants.FailedLoginLimitExceededErrorCode).Should().Be(10);
    }

    [Fact]
    public async Task GoogleAndAppleSignIn_WorkWhilePasswordLoginIsBlocked()
    {
        _googleAuth.Setup(auth => auth.ResolveOrCreateUserAsync("google-token", null, null)).ReturnsAsync(_alice);
        _appleAuth.Setup(auth => auth.ResolveOrCreateUserAsync("apple-token", null, null, null)).ReturnsAsync(_alice);
        var service = CreateService();
        await FailLoginsAsync(service, _alice, 10);
        await AssertBlockedAsync(service, _alice);

        var google = await service.GoogleLoginAsync(new GoogleLoginRequest { IdToken = "google-token" }, JwtConfig);
        var apple = await service.AppleLoginAsync(new AppleLoginRequest { IdToken = "apple-token" }, JwtConfig);

        google.UserId.Should().Be(_alice.Id);
        apple.UserId.Should().Be(_alice.Id);
    }

    [Fact]
    public async Task Limit_IsReadLiveFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:FailedLoginLimitPerHour"] = "2" })
            .Build();
        var service = CreateService(configuration);
        await FailLoginsAsync(service, _alice, 2);
        await AssertBlockedAsync(service, _alice);

        configuration["Auth:FailedLoginLimitPerHour"] = "3";

        await FailLoginsAsync(service, _alice, 1);
    }

    private AuthService CreateService(IConfiguration? configuration = null)
    {
        User[] users = [_alice, _bob];
        var repository = new Mock<IUserRepository>();
        repository.Setup(r => r.GetByEmailAsync(It.IsAny<string>()))
            .ReturnsAsync((string email) => users.SingleOrDefault(user => user.Email == email));
        repository.Setup(r => r.GetFirstOrDefaultAsync(It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((Expression<Func<User, bool>> predicate, string? _) =>
                users.SingleOrDefault(predicate.Compile()));

        return new AuthService(
            repository.Object,
            _googleAuth.Object,
            _appleAuth.Object,
            _verifier,
            new FailedLoginRateLimiter(configuration ?? new ConfigurationBuilder().Build(), _clock));
    }

    private static User CreateUser(int id, string email) => new()
    {
        Id = id,
        Email = email,
        NativeLanguage = "en",
        CurrentLearningLanguage = "zh-CN",
    };

    private static Task<UserSession> LoginAsync(AuthService service, User user, string password) =>
        service.LoginAsync(new LoginRequest { Email = user.Email, Password = password }, JwtConfig);

    private static async Task FailLoginsAsync(AuthService service, User user, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await FluentActions.Awaiting(() => LoginAsync(service, user, WrongPassword))
                .Should().ThrowAsync<BusinessException>()
                .WithMessage("Username or Password is incorrect");
        }
    }

    // Uses the right password, so only the limit can reject the attempt.
    private static async Task AssertBlockedAsync(AuthService service, User user)
    {
        var failure = await FluentActions.Awaiting(() => LoginAsync(service, user, RightPassword))
            .Should().ThrowAsync<BusinessException>()
            .WithMessage("Too many failed sign-in attempts. Please try again later.");
        failure.Which.ErrorCode.Should().Be(42906);
    }

    private sealed class CountingPasswordVerifier : IPasswordVerificationService
    {
        private int _checks;

        public int Checks => _checks;

        public Task Release { get; set; } = Task.CompletedTask;

        public async Task<bool> VerifyAsync(User user, string password)
        {
            Interlocked.Increment(ref _checks);
            await Release;
            return password == RightPassword;
        }
    }
}
