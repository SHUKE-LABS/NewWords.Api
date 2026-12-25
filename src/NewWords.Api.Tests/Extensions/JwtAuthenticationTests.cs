using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Api.Framework.Helper;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Controllers;
using NewWords.Api.Exceptions;
using NewWords.Api.Extensions;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Extensions;

/// <summary>The production JWT bearer setup over HTTP, with a real user repository on SQLite.</summary>
public sealed class JwtAuthenticationTests : IAsyncLifetime
{
    private const int ExistingUserId = 1;
    private const int DeletedUserId = 2;
    private const int MissingUserId = 3;

    private static readonly JwtConfig Jwt = new()
    {
        Issuer = "newwords-tests",
        SymmetricSecurityKey = "a-test-signing-key-that-is-long-enough-for-every-hmac-algorithm-in-use",
        TokenExpiresInDays = 7
    };

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"newwords-jwt-{Guid.NewGuid():N}.db");
    private SqlSugarClient _db = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private Action _afterAuthentication = () => { };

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
                SessionVersion INTEGER NOT NULL DEFAULT 0,
                NativeLanguage TEXT NOT NULL DEFAULT 'zh',
                CurrentLearningLanguage TEXT NOT NULL DEFAULT 'en',
                LanguageSetupCompleted INTEGER NOT NULL DEFAULT 1,
                CreatedAt INTEGER NOT NULL DEFAULT 1,
                UpdatedAt INTEGER NULL,
                DeletedAt INTEGER NULL,
                LastStoryGenerationAt INTEGER NULL
            );
            INSERT INTO Users (Id, Email, DeletedAt) VALUES
                ({ExistingUserId}, 'existing@example.com', NULL),
                ({DeletedUserId}, 'deleted@example.com', 5);
            """);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddExceptionHandler<AppExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton<IUserRepository>(new UserRepository(_db));
        builder.Services.AddJwtAuthentication(Jwt);
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(AccountController).Assembly);
        builder.Services.AddSingleton(Options.Create(Jwt));
        builder.Services.AddSingleton(Mock.Of<IAccountService>());
        builder.Services.AddSingleton(Mock.Of<IAccountDeletionService>());
        builder.Services.AddSingleton(Mock.Of<IEmailVerificationService>());
        builder.Services.AddSingleton(Mock.Of<IPasswordResetService>());
        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.Use((context, next) =>
        {
            _afterAuthentication();
            return next(context);
        });
        _app.MapControllers();
        _app.MapGet("/protected", () => "ok").RequireAuthorization();
        _app.MapGet("/anonymous", () => "ok").AllowAnonymous();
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
    [InlineData(ExistingUserId, HttpStatusCode.OK)]
    [InlineData(DeletedUserId, HttpStatusCode.Unauthorized)]
    [InlineData(MissingUserId, HttpStatusCode.Unauthorized)]
    public async Task ProtectedEndpoint_RequiresAnExistingUser(int userId, HttpStatusCode expected)
    {
        var response = await GetAsync("/protected", TokenFor(userId));

        response.StatusCode.Should().Be(expected);
    }

    [Theory]
    [InlineData(0, HttpStatusCode.OK)]
    [InlineData(1, HttpStatusCode.Unauthorized)]
    public async Task ProtectedEndpoint_CountsATokenWithoutTheVersionClaimAsVersionZero(
        int userVersion, HttpStatusCode expected)
    {
        SetVersion(userVersion);

        var response = await GetAsync("/protected", TokenFor(ExistingUserId));

        response.StatusCode.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("00")]
    [InlineData("1")]
    public async Task ProtectedEndpoint_RejectsAnyOtherVersionAtVersionZero(string version)
    {
        var response = await GetAsync("/protected", Token(VersionedClaims(ExistingUserId, version)));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithoutANumericUserId_Returns401()
    {
        var notNumeric = await GetAsync("/protected", Token(new Claim(ClaimTypes.NameIdentifier, "abc")));
        var missing = await GetAsync("/protected", Token(new Claim(ClaimTypes.Email, "existing@example.com")));

        notNumeric.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        missing.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ProtectedEndpoint_WhenTheUserCheckHitsADatabaseError_ReportsAFailureInsteadOf401()
    {
        _db.Ado.ExecuteCommand("DROP TABLE Users");

        var response = await GetAsync("/protected", TokenFor(ExistingUserId));

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the exception handler reports failures in the body");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("successful").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AnonymousEndpoint_IgnoresADeletedAccountsToken()
    {
        var response = await GetAsync("/anonymous", TokenFor(DeletedUserId));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("ok");
    }

    [Fact]
    public async Task RefreshToken_ContinuesTheSessionWithTheNormalLifetime()
    {
        SetVersion(3);
        var presented = Token(VersionedClaims(ExistingUserId, "3"));

        var before = DateTime.UtcNow;
        var refreshed = await RefreshedTokenAsync(presented);
        var after = DateTime.UtcNow;

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(refreshed);
        string ClaimValue(string type) => jwt.Claims.Single(claim => claim.Type == type).Value;
        ClaimValue(ClaimTypes.NameIdentifier).Should().Be(ExistingUserId.ToString());
        ClaimValue(ClaimTypes.Email).Should().Be("user@example.com");
        ClaimValue(SessionClaims.VersionClaimType).Should().Be("3");
        // The JWT stores whole seconds.
        jwt.ValidTo.Should().BeOnOrAfter(before.AddDays(Jwt.TokenExpiresInDays).AddSeconds(-1))
            .And.BeOnOrBefore(after.AddDays(Jwt.TokenExpiresInDays));
        (await StatusAsync(refreshed)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(presented)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RefreshToken_WithoutACurrentSession_Returns401()
    {
        SetVersion(1);
        var rejected = new Dictionary<string, string?>
        {
            ["no JWT"] = null,
            ["expired"] = TokenHelper.JwtTokenGenerator(
                VersionedClaims(ExistingUserId, "1"), Jwt.Issuer, Jwt.SymmetricSecurityKey,
                expireInDays: -1, notBeforeInMinutes: 2 * 24 * 60),
            ["deleted user"] = Token(VersionedClaims(DeletedUserId, "1")),
            ["ended version"] = Token(VersionedClaims(ExistingUserId, "0")),
        };

        foreach (var (reason, token) in rejected)
        {
            (await RefreshAsync(token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, reason);
        }

        // The same claims are accepted when nothing is wrong with them.
        await RefreshedTokenAsync(Token(VersionedClaims(ExistingUserId, "1")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshToken_FromAnEndedVersion_Returns401(bool versionRaisedDuringTheRefresh)
    {
        if (versionRaisedDuringTheRefresh)
        {
            _afterAuthentication = () => SetVersion(1);
        }

        var refreshed = await RefreshedTokenAsync(Token(VersionedClaims(ExistingUserId, "0")));
        _afterAuthentication = () => { };
        SetVersion(1);

        (await StatusAsync(refreshed)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RefreshToken_WithoutTheVersionClaim_WorksAtVersionZero()
    {
        var refreshed = await RefreshedTokenAsync(TokenFor(ExistingUserId));

        (await StatusAsync(refreshed)).Should().Be(HttpStatusCode.OK);
    }

    private void SetVersion(int version) =>
        _db.Ado.ExecuteCommand($"UPDATE Users SET SessionVersion = {version}");

    private async Task<string> RefreshedTokenAsync(string token)
    {
        var response = await RefreshAsync(token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("successful").GetBoolean().Should().BeTrue();
        return body.GetProperty("data").GetProperty("token").GetString()!;
    }

    // The path and the body are those of the installed app versions.
    private Task<HttpResponseMessage> RefreshAsync(string? token) =>
        SendAsync(HttpMethod.Post, "/account/refreshToken", token, JsonContent.Create(new { }));

    private async Task<HttpStatusCode> StatusAsync(string token) =>
        (await GetAsync("/protected", token)).StatusCode;

    private Task<HttpResponseMessage> GetAsync(string path, string token) =>
        SendAsync(HttpMethod.Get, path, token);

    private Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string? token, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (token != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request);
    }

    private static Claim[] VersionedClaims(int userId, string version) =>
    [
        .. TokenHelper.ClaimsGenerator(userId, userId.ToString(), "user@example.com"),
        new Claim(SessionClaims.VersionClaimType, version),
    ];

    private static string TokenFor(int userId) =>
        Token(TokenHelper.ClaimsGenerator(userId, userId.ToString(), "user@example.com"));

    private static string Token(params Claim[] claims) =>
        TokenHelper.JwtTokenGenerator(claims, Jwt.Issuer, Jwt.SymmetricSecurityKey, Jwt.TokenExpiresInDays);
}
