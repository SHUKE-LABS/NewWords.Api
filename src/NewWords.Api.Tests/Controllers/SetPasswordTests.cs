using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Api.Framework;
using Api.Framework.Helper;
using Api.Framework.Models;
using FluentAssertions;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Controllers;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Extensions;
using NewWords.Api.Models;
using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Controllers;

/// <summary>
/// <c>POST /Account/SetPassword</c> over HTTP with the real services on SQLite. Every request has its own
/// connection, so concurrent requests compete as they do in production. Known ID tokens are accepted by a
/// fake; every other token goes to the real verifiers, which must refuse it without a network call.
/// </summary>
public sealed class SetPasswordTests : IAsyncLifetime
{
    // Alice and Bob have no password. Carol has one, and a linked Google account.
    private const int AliceId = 1;
    private const int CarolId = 3;
    private const string NewPassword = "new-password";
    private const string Outage = "provider-outage";

    private static readonly string CarolPasswordHash =
        BCrypt.Net.BCrypt.HashPassword("carol-password", workFactor: 4);

    private static readonly JwtConfig Jwt = new()
    {
        Issuer = "newwords-tests",
        SymmetricSecurityKey = "a-test-signing-key-that-is-long-enough-for-every-hmac-algorithm-in-use",
        TokenExpiresInDays = 1,
    };

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"newwords-set-{Guid.NewGuid():N}.db");
    private readonly FakeVerifiers _verifiers = new();
    private readonly RecordingLoggerProvider _logs = new();
    private SqlSugarClient _db = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _db = CreateDatabaseClient();
        _db.Ado.ExecuteCommand($"""
            CREATE TABLE Users (
                Id INTEGER PRIMARY KEY,
                Email TEXT NOT NULL,
                EmailVerified INTEGER NOT NULL DEFAULT 0,
                Salt TEXT NOT NULL DEFAULT '',
                Gravatar TEXT NOT NULL DEFAULT '',
                PasswordHash TEXT NOT NULL DEFAULT '',
                SessionVersion INTEGER NOT NULL DEFAULT 0,
                NativeLanguage TEXT NOT NULL DEFAULT 'zh',
                CurrentLearningLanguage TEXT NOT NULL DEFAULT 'en',
                LanguageSetupCompleted INTEGER NOT NULL DEFAULT 1,
                CreatedAt INTEGER NOT NULL DEFAULT 1,
                UpdatedAt INTEGER NULL,
                DeletedAt INTEGER NULL,
                LastStoryGenerationAt INTEGER NULL
            );
            CREATE TABLE UserExternalLogin (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Provider TEXT NOT NULL,
                ProviderSubject TEXT NOT NULL,
                CreatedAt INTEGER NOT NULL,
                RefreshToken TEXT NULL
            );
            INSERT INTO Users (Id, Email, PasswordHash) VALUES
                (1, 'alice@example.com', ''),
                (2, 'bob@example.com', ''),
                (3, 'carol@example.com', '{CarolPasswordHash}');
            INSERT INTO UserExternalLogin (UserId, Provider, ProviderSubject, CreatedAt) VALUES
                (1, 'google', 'alice-google', 1),
                (1, 'apple', 'alice-apple', 1),
                (2, 'google', 'bob-google', 1),
                (2, 'apple', 'bob-apple', 1),
                (3, 'google', 'carol-google', 1);
            """);

        var builder = WebApplication.CreateSlimBuilder();
        // A filter for this provider, because the levels in appsettings.json override the minimum level.
        builder.Logging.ClearProviders().AddProvider(_logs)
            .AddFilter<RecordingLoggerProvider>(null, LogLevel.Trace);
        var services = builder.Services;
        services.AddExceptionHandler<AppExceptionHandler>();
        services.AddProblemDetails();
        services.AddControllers().AddApplicationPart(typeof(AccountController).Assembly);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ISqlSugarClient>(_ => CreateDatabaseClient());
        services.AddScoped(typeof(IRepositoryBase<>), typeof(RepositoryBase<>));
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IPasswordVerificationService, PasswordVerificationService>();
        services.AddSingleton<IFailedLoginRateLimiter, FailedLoginRateLimiter>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IGoogleAuthService, GoogleAuthService>();
        services.AddScoped<IAppleAuthService, AppleAuthService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddSingleton<IGoogleIdTokenVerifier>(_verifiers);
        services.AddSingleton<IAppleIdTokenVerifier>(_verifiers);
        services.AddSingleton(Mock.Of<IAppleSignInClient>());
        services.AddSingleton(Mock.Of<IPasswordResetService>());
        services.AddSingleton(Mock.Of<IAccountDeletionService>());
        services.AddSingleton(Mock.Of<IEmailVerificationService>());
        services.AddSingleton(Options.Create(Jwt));
        services.AddJwtAuthentication(Jwt);
        services.AddAuthorization();
        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        _app.Urls.Add("http://127.0.0.1:0");
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _db.Dispose();
        File.Delete(_databasePath);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("apple")]
    public async Task WithALinkedIdToken_AddsAPasswordAndKeepsEverythingElse(string provider)
    {
        var idToken = $"alice-{provider}";
        var google = await SignInAsync("GoogleLogin", new { idToken = "alice-google" });
        var apple = await SignInAsync("AppleLogin", new { idToken = "alice-apple" });
        (await HasPasswordAsync(google)).Should().BeFalse();
        _logs.Entries.Clear();

        var answer = await SetPasswordAsync(google, NewPassword, provider, idToken);

        AssertNotLogged(NewPassword, idToken);
        answer.GetProperty("successful").GetBoolean().Should().BeTrue();
        (await HasPasswordAsync(google)).Should().BeTrue("the current session stays valid");
        (await HasPasswordAsync(apple)).Should().BeTrue("the other session stays valid");
        await AssertSignsInAliceAsync("Login", new { email = "alice@example.com", password = NewPassword });
        await AssertSignsInAliceAsync("GoogleLogin", new { idToken = "alice-google" });
        await AssertSignsInAliceAsync("AppleLogin", new { idToken = "alice-apple" });
    }

    [Theory]
    [InlineData("google", null)]
    [InlineData("google", " ")]
    [InlineData("google", "bob-google")]
    [InlineData("google", "unlinked-google")]
    [InlineData("google", "alice-apple")]
    [InlineData("google", "a.b.c")]
    [InlineData("google", "aGVsbG8.d29ybGQ.c2ln")]
    [InlineData("apple", null)]
    [InlineData("apple", "bob-apple")]
    [InlineData("apple", "unlinked-apple")]
    [InlineData("apple", "alice-google")]
    [InlineData("apple", "a.b.c")]
    [InlineData("apple", "aGVsbG8.d29ybGQ.c2ln")]
    [InlineData(null, "alice-google")]
    [InlineData("github", "alice-google")]
    public async Task WithoutALinkedIdToken_IsRefusedAndKeepsThePasswordEmpty(string? provider, string? idToken)
    {
        var answer = await SetPasswordAsync(JwtOf(AliceId), NewPassword, provider, idToken);

        AssertRefused(answer, AuthConstants.IdentityNotConfirmedErrorCode);
        StoredHash(AliceId).Should().BeEmpty();
        AssertNotLogged(NewPassword, idToken);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("apple")]
    public async Task WhenTheProviderIsUnreachable_DoesNotBlameTheIdToken(string provider)
    {
        var answer = await SetPasswordAsync(JwtOf(AliceId), NewPassword, provider, Outage);

        AssertRefused(answer, FrameworkConstants.DefaultErrorCode);
        StoredHash(AliceId).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("        ")]
    [InlineData("5char")]
    public async Task WithABadPassword_IsRefusedAndKeepsThePasswordEmpty(string? password)
    {
        var answer = await SetPasswordAsync(JwtOf(AliceId), password, "google", "alice-google");

        AssertRefused(answer, FrameworkConstants.DefaultErrorCode);
        answer.GetProperty("message").GetString().Should().Be(PasswordResetService.FindPasswordProblem(password));
        StoredHash(AliceId).Should().BeEmpty();
        AssertNotLogged(password, "alice-google");
    }

    [Fact]
    public async Task ForAnAccountWithAPassword_IsRefusedAndKeepsIt()
    {
        var answer = await SetPasswordAsync(JwtOf(CarolId), NewPassword, "google", "carol-google");

        AssertRefused(answer, AuthConstants.PasswordAlreadySetErrorCode);
        StoredHash(CarolId).Should().Be(CarolPasswordHash);
        _verifiers.Calls.Should().Be(0);
        AssertNotLogged(NewPassword, "carol-google");
    }

    [Fact]
    public async Task TwoConcurrentRequests_SetThePasswordOnce()
    {
        // The token is checked after the read of the empty password, so both requests have seen it.
        _verifiers.WaitForCalls(2);
        string[] passwords = ["first-password", "second-password"];

        var answers = await Task.WhenAll(passwords.Select(password =>
            SetPasswordAsync(JwtOf(AliceId), password, "google", "alice-google")));

        var winner = Array.FindIndex(answers, answer => answer.GetProperty("successful").GetBoolean());
        winner.Should().BeGreaterThanOrEqualTo(0);
        AssertRefused(answers[1 - winner], AuthConstants.PasswordAlreadySetErrorCode);
        BCrypt.Net.BCrypt.Verify(passwords[winner], StoredHash(AliceId)).Should().BeTrue();
        AssertNotLogged([.. passwords, "alice-google"]);
    }

    [Fact]
    public async Task WithoutAJwt_Returns401()
    {
        var response = await _client.PostAsJsonAsync(
            "/Account/SetPassword", new { newPassword = NewPassword, provider = "google", idToken = "alice-google" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        StoredHash(AliceId).Should().BeEmpty();
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???.***")]
    [InlineData("aGVsbG8.d29ybGQ.c2ln")] // hello.world.sig
    [InlineData("W10.W10.c2ln")] // [].[].sig
    [InlineData("bnVsbA.bnVsbA.c2ln")] // null.null.sig
    [InlineData("e30.eyJleHAiOiJhYmMifQ.c2ln")] // {}.{"exp":"abc"}.sig
    public async Task GoogleVerifier_RefusesAMalformedTokenWithoutQuotingIt(string idToken)
    {
        var act = () => FakeVerifiers.RealGoogle.VerifyAsync(idToken);

        var exception = (await act.Should().ThrowAsync<BusinessException>()).Which;
        exception.Message.Should().Be("Invalid or expired sign-in ID token");
        exception.InnerException.Should().BeNull();
    }

    private static string JwtOf(int userId)
    {
        var user = new User { Id = userId, Email = "user@example.com" };
        return TokenHelper.JwtTokenGenerator(
            SessionClaims.Create(user), Jwt.Issuer, Jwt.SymmetricSecurityKey, Jwt.TokenExpiresInDays);
    }

    private static void AssertRefused(JsonElement answer, int errorCode)
    {
        answer.GetProperty("successful").GetBoolean().Should().BeFalse();
        answer.GetProperty("errorCode").GetInt32().Should().Be(errorCode);
    }

    private void AssertNotLogged(params string?[] secrets)
    {
        var entries = _logs.Entries.ToArray();
        entries.Should().Contain(entry => entry.Contains($"with arguments ({typeof(SetPasswordRequest).FullName}"),
            "the log must cover the action arguments, or this check proves nothing");
        foreach (var secret in secrets.Where(secret => !string.IsNullOrWhiteSpace(secret)))
        {
            entries.Should().NotContain(entry => entry.Contains(secret!));
        }
    }

    private async Task<JsonElement> SetPasswordAsync(string jwt, string? password, string? provider, string? idToken)
    {
        var response = await SendAsync(
            HttpMethod.Post, "/Account/SetPassword", jwt, new { newPassword = password, provider, idToken });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string> SignInAsync(string action, object body)
    {
        var response = await _client.PostAsJsonAsync($"/Auth/{action}", body);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        return answer.GetProperty("data").GetProperty("token").GetString()!;
    }

    private async Task AssertSignsInAliceAsync(string action, object body)
    {
        var profile = await ProfileAsync(await SignInAsync(action, body));
        profile.GetProperty("userId").GetInt32().Should().Be(AliceId);
    }

    private async Task<bool> HasPasswordAsync(string jwt)
    {
        return (await ProfileAsync(jwt)).GetProperty("hasPassword").GetBoolean();
    }

    private async Task<JsonElement> ProfileAsync(string jwt)
    {
        var response = await SendAsync(HttpMethod.Get, "/User/MyProfile", jwt);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string jwt, object? body = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = body == null ? null : JsonContent.Create(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return _client.SendAsync(request);
    }

    private string StoredHash(int userId) => _db.Queryable<User>().Single(user => user.Id == userId).PasswordHash;

    private SqlSugarClient CreateDatabaseClient() => new(new ConnectionConfig
    {
        ConnectionString = $"DataSource={_databasePath};Pooling=False",
        DbType = DbType.Sqlite,
        IsAutoCloseConnection = true
    });

    /// <summary>Accepts tokens such as "alice-google", whose subject is the token itself.</summary>
    private sealed class FakeVerifiers : IGoogleIdTokenVerifier, IAppleIdTokenVerifier
    {
        public static readonly GoogleIdTokenVerifier RealGoogle =
            new(Options.Create(new GoogleOAuthConfig { ClientId = "google-client" }));

        private readonly AppleIdTokenVerifier _realApple = new(
            new HttpClient(new NoNetworkHandler()),
            new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new AppleSignInOptions { ClientId = "apple-client" }),
            TimeProvider.System);

        private readonly TaskCompletionSource _allCalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;
        private int _expectedCalls;

        public int Calls => _calls;

        /// <summary>Holds every call back until there are <paramref name="count"/> of them.</summary>
        public void WaitForCalls(int count) => _expectedCalls = count;

        async Task<GoogleJsonWebSignature.Payload> IGoogleIdTokenVerifier.VerifyAsync(string idToken)
        {
            await EnterAsync(idToken);
            return idToken.EndsWith("-google")
                ? new GoogleJsonWebSignature.Payload { Subject = idToken }
                : await RealGoogle.VerifyAsync(idToken);
        }

        async Task<AppleIdTokenPayload> IAppleIdTokenVerifier.VerifyAsync(string idToken)
        {
            await EnterAsync(idToken);
            return idToken.EndsWith("-apple")
                ? new AppleIdTokenPayload(idToken, null, false, false)
                : await _realApple.VerifyAsync(idToken);
        }

        private async Task EnterAsync(string idToken)
        {
            if (Interlocked.Increment(ref _calls) >= _expectedCalls)
            {
                _allCalled.TrySetResult();
            }

            await _allCalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (idToken == Outage)
            {
                throw new HttpRequestException("The provider is unreachable.");
            }
        }
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("A malformed token must not cause a network call.");
        }
    }

    /// <summary>Keeps every log entry of the host, whatever its level.</summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue($"{formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }
}
