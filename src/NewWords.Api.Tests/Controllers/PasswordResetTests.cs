using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Framework;
using Api.Framework.Helper;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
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
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using NewWords.Api.Tests.Services;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Controllers;

/// <summary>Password reset over HTTP, with the real services on SQLite and a fake mail sender.</summary>
public sealed class PasswordResetTests : IAsyncLifetime
{
    private const string Alice = "alice@example.com";
    private const string GoogleOnly = "google@example.com";
    private const string OldPassword = "old-password";
    private const string NewPassword = "new-password";
    private const string InvalidLink = "This password reset link is invalid or expired.";

    private static readonly string OldPasswordHash = BCrypt.Net.BCrypt.HashPassword(OldPassword, workFactor: 4);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"newwords-reset-{Guid.NewGuid():N}.db");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeEmailSender _mail = new();
    private SqlSugarClient _db = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _db = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = $"DataSource={_databasePath};Pooling=False",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = true
        });
        _db.Ado.ExecuteCommand($"""
            CREATE TABLE Users (
                Id INTEGER PRIMARY KEY,
                Email TEXT NOT NULL,
                EmailVerified INTEGER NOT NULL DEFAULT 0,
                Salt TEXT NOT NULL DEFAULT '',
                Gravatar TEXT NOT NULL DEFAULT '',
                PasswordHash TEXT NOT NULL DEFAULT '',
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
            CREATE TABLE PasswordResetToken (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL,
                Email TEXT NOT NULL,
                TokenHash TEXT NOT NULL UNIQUE,
                CreatedAt INTEGER NOT NULL,
                ExpiresAt INTEGER NOT NULL,
                ConsumedAt INTEGER NULL,
                InvalidatedAt INTEGER NULL
            );
            INSERT INTO Users (Id, Email, PasswordHash, DeletedAt) VALUES
                (1, '{Alice}', '{OldPasswordHash}', NULL),
                (2, '{GoogleOnly}', '', NULL),
                (3, 'deleted@example.com', '{OldPasswordHash}', 5);
            INSERT INTO UserExternalLogin (UserId, Provider, ProviderSubject, CreatedAt) VALUES (2, 'google', 'g-2', 1);
            """);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddExceptionHandler<AppExceptionHandler>();
        services.AddProblemDetails();
        services.AddControllers().AddApplicationPart(typeof(AccountController).Assembly);
        services.AddSingleton<ISqlSugarClient>(_db);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(typeof(IRepositoryBase<>), typeof(RepositoryBase<>));
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<IPasswordVerificationService, PasswordVerificationService>();
        services.AddSingleton<IFailedLoginRateLimiter, FailedLoginRateLimiter>();
        services.AddSingleton<IPasswordResetRateLimiter, PasswordResetRateLimiter>();
        services.AddSingleton<IEmailSender>(_mail);
        services.AddSingleton<IPasswordResetService, PasswordResetService>();
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton(Mock.Of<IGoogleAuthService>());
        services.AddSingleton(Mock.Of<IAppleAuthService>());
        services.AddSingleton(Mock.Of<IAccountService>());
        services.AddSingleton(Mock.Of<IAccountDeletionService>());
        services.AddSingleton(Mock.Of<IEmailVerificationService>());
        services.Configure<EmailVerificationOptions>(options =>
            options.PasswordResetUrl = "https://api.example.test/Account/ResetPassword");
        var jwt = new JwtConfig
        {
            Issuer = "newwords-tests",
            SymmetricSecurityKey = "a-test-signing-key-that-is-long-enough-for-every-hmac-algorithm-in-use",
            TokenExpiresInDays = 1,
        };
        services.AddSingleton(Options.Create(jwt));
        services.AddJwtAuthentication(jwt);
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

    [Fact]
    public async Task Request_AnswersTheSame_ButOnlyAKnownAddressGetsAMailAndAHashedToken()
    {
        var unknown = await RequestAsync("nobody@example.com");
        var deleted = await RequestAsync("deleted@example.com");
        _mail.Sent.Should().BeEmpty();
        Tokens().Should().BeEmpty();

        var known = await RequestAsync(" Alice@Example.com ");

        known.Should().Be(unknown).And.Be(deleted);
        known.Should().Contain("\"successful\":true");
        var mail = _mail.Sent.Should().ContainSingle().Subject;
        mail.Recipient.Should().Be(Alice);
        mail.Html.Should().Contain("https://api.example.test/Account/ResetPassword?token=");
        var rawToken = TokenIn(mail);
        var stored = Tokens().Should().ContainSingle().Subject;
        stored.UserId.Should().Be(1);
        stored.TokenHash.Should().Be(CommonHelper.CalculateSha256Hash(rawToken)).And.NotBe(rawToken);
        (stored.ExpiresAt - stored.CreatedAt).Should().Be(60 * 60);
    }

    [Fact]
    public async Task Request_WhenTheMailFails_AnswersTheSameAndKeepsTheOlderLink()
    {
        var olderToken = await RequestTokenAsync();
        var unknown = await RequestAsync("nobody@example.com");
        _mail.Fails = true;

        var known = await RequestAsync(Alice);

        known.Should().Be(unknown);
        (await ResetAsync(olderToken)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(Alice)]
    [InlineData(GoogleOnly)]
    public async Task Request_FourthWithinAnHour_AnswersTheSameAndSendsNoMail(string email)
    {
        var first = await RequestAsync(email);
        await RequestAsync(email);
        await RequestAsync(email);

        var fourth = await RequestAsync(email);

        fourth.Should().Be(first);
        _mail.Sent.Should().HaveCount(3);

        _clock.Advance(TimeSpan.FromMinutes(61));
        await RequestAsync(email);
        _mail.Sent.Should().HaveCount(4);
    }

    [Fact]
    public async Task Request_ForAGoogleOnlyAccount_NamesGoogleAndSendsNoLink()
    {
        await RequestAsync(GoogleOnly);

        var mail = _mail.Sent.Should().ContainSingle().Subject;
        mail.Text.Should().Contain("Sign in with Google");
        (mail.Html + mail.Text).Should().NotContain("http").And.NotContain("token");
        Tokens().Should().BeEmpty();
    }

    [Fact]
    public async Task Reset_WithAValidLink_ChangesThePasswordOnce()
    {
        var token = await RequestTokenAsync();
        for (var i = 0; i < AuthConstants.DefaultFailedLoginLimitPerHour; i++)
        {
            await LoginAsync("wrong-password");
        }

        (await LoginAsync(OldPassword)).Should().Contain(
            AuthConstants.FailedLoginLimitExceededErrorCode.ToString(), "the account is locked before the reset");

        // Opening the link, as a mail scanner does, does not use it up.
        var form = await _client.GetAsync($"/Account/ResetPassword?token={token}");
        form.StatusCode.Should().Be(HttpStatusCode.OK);
        form.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        form.Headers.CacheControl!.NoStore.Should().BeTrue();
        form.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        (await form.Content.ReadAsStringAsync()).Should().Contain($"value=\"{token}\"");

        var reset = await ResetAsync(token);

        reset.Status.Should().Be(HttpStatusCode.OK);
        reset.Page.Should().Contain("Password changed");
        (await LoginAsync(NewPassword)).Should().Contain("\"successful\":true");
        (await LoginAsync(OldPassword)).Should().Contain("\"successful\":false");
        AliceRow().EmailVerified.Should().Be(1);

        await AssertRejectedWithoutChangeAsync(token);
    }

    [Fact]
    public async Task Reset_WithAnExpiredReplacedOrUnknownToken_ChangesNothing()
    {
        var replaced = await RequestTokenAsync();
        var expired = await RequestTokenAsync();
        await AssertRejectedWithoutChangeAsync(replaced);

        _clock.Advance(TimeSpan.FromHours(1));
        await AssertRejectedWithoutChangeAsync(expired);
        await AssertRejectedWithoutChangeAsync("unknown");
        await AssertRejectedWithoutChangeAsync("");
    }

    [Fact]
    public async Task Reset_WhenTheUserUpdateChangesNoRow_KeepsTheTokenUnused()
    {
        var token = await RequestTokenAsync();
        _db.Ado.ExecuteCommand(
            "CREATE TRIGGER SkipUserUpdate BEFORE UPDATE ON Users BEGIN SELECT RAISE(IGNORE); END");

        (await ResetAsync(token)).Status.Should().Be(HttpStatusCode.BadRequest);

        Tokens().Single().ConsumedAt.Should().BeNull();
        AliceRow().PasswordHash.Should().Be(OldPasswordHash);

        _db.Ado.ExecuteCommand("DROP TRIGGER SkipUserUpdate");
        (await ResetAsync(token)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("short", "short")]
    [InlineData("       ", "       ")]
    [InlineData(NewPassword, "different")]
    [InlineData(NewPassword, null)]
    public async Task Reset_WithABadPassword_ShowsTheFormAgainAndKeepsTheToken(string? password, string? confirmation)
    {
        var token = await RequestTokenAsync();

        var (status, page) = await ResetAsync(token, password, confirmation);

        status.Should().Be(HttpStatusCode.BadRequest);
        page.Should().Contain("<form").And.Contain($"value=\"{token}\"").And.Contain("role='alert'");
        AliceRow().PasswordHash.Should().Be(OldPasswordHash);
        (await ResetAsync(token)).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void Form_EncodesTheToken()
    {
        var page = PasswordResetPages.Form("\"><script>").Content;

        page.Should().Contain("<form").And.NotContain("<script>");
    }

    private async Task AssertRejectedWithoutChangeAsync(string token)
    {
        var user = JsonSerializer.Serialize(AliceRow());
        var tokens = JsonSerializer.Serialize(Tokens());

        var opened = await _client.GetAsync($"/Account/ResetPassword?token={token}");
        opened.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await opened.Content.ReadAsStringAsync()).Should().Contain(InvalidLink).And.NotContain("<form");
        (string? Password, string? Confirmation)[] inputs =
            [("another-password", "another-password"), ("another-password", "different"), ("short", "short"), (null, null)];
        foreach (var (password, confirmation) in inputs)
        {
            var (status, page) = await ResetAsync(token, password, confirmation);
            status.Should().Be(HttpStatusCode.BadRequest);
            page.Should().Contain(InvalidLink).And.NotContain("<form");
        }

        JsonSerializer.Serialize(AliceRow()).Should().Be(user);
        JsonSerializer.Serialize(Tokens()).Should().Be(tokens);
    }

    private async Task<string> RequestAsync(string email)
    {
        var response = await _client.PostAsJsonAsync("/Account/RequestPasswordReset", new { email });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> RequestTokenAsync()
    {
        await RequestAsync(Alice);
        return TokenIn(_mail.Sent[^1]);
    }

    private Task<(HttpStatusCode Status, string Page)> ResetAsync(string token)
    {
        return ResetAsync(token, NewPassword, NewPassword);
    }

    private async Task<(HttpStatusCode Status, string Page)> ResetAsync(
        string token, string? password, string? confirmation)
    {
        var fields = new Dictionary<string, string> { ["token"] = token };
        if (password != null)
        {
            fields["password"] = password;
        }

        if (confirmation != null)
        {
            fields["confirmation"] = confirmation;
        }

        var response = await _client.PostAsync("/Account/ResetPassword", new FormUrlEncodedContent(fields));
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> LoginAsync(string password)
    {
        var response = await _client.PostAsJsonAsync("/Auth/Login", new { email = Alice, password });
        return await response.Content.ReadAsStringAsync();
    }

    private User AliceRow() => _db.Queryable<User>().Single(user => user.Email == Alice);

    private List<PasswordResetToken> Tokens() => _db.Queryable<PasswordResetToken>().ToList();

    private static string TokenIn(SentMail mail) => Regex.Match(mail.Text, @"\?token=(\S+)").Groups[1].Value;

    private sealed record SentMail(string Recipient, string Html, string Text);

    private sealed class FakeEmailSender : IEmailSender
    {
        public List<SentMail> Sent { get; } = [];

        public bool Fails { get; set; }

        public Task SendAsync(
            string recipient,
            string subject,
            string htmlBody,
            string textBody,
            CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new BusinessException("Could not send the mail.");
            }

            Sent.Add(new SentMail(recipient, htmlBody, textBody));
            return Task.CompletedTask;
        }
    }
}
