using System.Net;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewWords.Api.Extensions;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Extensions;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Health_ReportsTheFullCommitWhileTheDatabaseAnswers()
    {
        var (status, body) = await GetHealthAsync(DbType.Sqlite, "DataSource=:memory:");

        status.Should().Be(HttpStatusCode.OK);
        var version = typeof(HealthEndpoint).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!;
        var commit = JsonDocument.Parse(body).RootElement.GetProperty("commit").GetString();
        commit.Should().MatchRegex("^[0-9a-f]{40}$");
        version.InformationalVersion.Should().EndWith("+" + commit);
    }

    [Fact]
    public async Task Health_Answers503WithoutErrorDetailWhileTheDatabaseIsDown()
    {
        var (status, body) = await GetHealthAsync(
            DbType.MySql, "Server=127.0.0.1;Port=1;Database=words;Uid=someone;Pwd=hidden;");

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.Should().Be("""{"status":"unavailable"}""");
    }

    [Theory]
    [InlineData("1.0.0+581fd34c0ffee", "581fd34c0ffee")]
    [InlineData("1.0.0", "unknown")]
    [InlineData(null, "unknown")]
    public void CommitOf_ReadsTheCommitAfterThePlus(string? informationalVersion, string expected)
    {
        HealthEndpoint.CommitOf(informationalVersion).Should().Be(expected);
    }

    // Every other endpoint requires a signed-in user, so an answer also shows that /health is anonymous.
    private static async Task<(HttpStatusCode Status, string Body)> GetHealthAsync(DbType dbType, string connection)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication().AddJwtBearer();
        builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
        builder.Services.AddScoped<ISqlSugarClient>(_ => new SqlSugarClient(new ConnectionConfig
        {
            DbType = dbType,
            ConnectionString = connection,
            IsAutoCloseConnection = true
        }));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealth();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync("/health");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
