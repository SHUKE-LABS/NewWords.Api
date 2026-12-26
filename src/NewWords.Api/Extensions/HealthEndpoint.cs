using System.Reflection;
using SqlSugar;

namespace NewWords.Api.Extensions;

/// <summary>
/// Anonymous <c>GET /health</c>. It answers 200 only when the database answers, and names the commit the
/// running assembly was built from, so <c>deploy/release.sh</c> can tell which release is serving.
/// </summary>
public static class HealthEndpoint
{
    private static readonly string Commit = CommitOf(typeof(HealthEndpoint).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static void MapHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health", async (ISqlSugarClient db, ILoggerFactory loggers) =>
        {
            try
            {
                await db.Ado.GetScalarAsync("SELECT 1");
                return Results.Ok(new { status = "ok", commit = Commit });
            }
            catch (Exception e)
            {
                loggers.CreateLogger(typeof(HealthEndpoint)).LogError(e, "Health check failed: the database does not answer");
                return Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).AllowAnonymous();
    }

    /// <summary>The build writes the version as <c>1.0.0+&lt;commit SHA&gt;</c>.</summary>
    internal static string CommitOf(string? informationalVersion)
    {
        var parts = (informationalVersion ?? "").Split('+', 2);
        return parts.Length == 2 ? parts[1] : "unknown";
    }
}
