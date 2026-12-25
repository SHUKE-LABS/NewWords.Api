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
using NewWords.Api.Exceptions;
using NewWords.Api.Extensions;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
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
        SymmetricSecurityKey = "a-test-signing-key-that-is-long-enough-for-every-hmac-algorithm-in-use"
    };

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"newwords-jwt-{Guid.NewGuid():N}.db");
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
        _app = builder.Build();
        _app.UseExceptionHandler();
        _app.UseAuthentication();
        _app.UseAuthorization();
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
        _db.Ado.ExecuteCommand($"UPDATE Users SET SessionVersion = {userVersion}");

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
        var claims = TokenHelper.ClaimsGenerator(ExistingUserId, "1", "existing@example.com")
            .Append(new Claim(SessionClaims.VersionClaimType, version));

        var response = await GetAsync("/protected", Token(claims.ToArray()));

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

    private Task<HttpResponseMessage> GetAsync(string path, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(request);
    }

    private static string TokenFor(int userId) =>
        Token(TokenHelper.ClaimsGenerator(userId, userId.ToString(), "user@example.com"));

    private static string Token(params Claim[] claims) =>
        TokenHelper.JwtTokenGenerator(claims, Jwt.Issuer, Jwt.SymmetricSecurityKey, 1);
}
