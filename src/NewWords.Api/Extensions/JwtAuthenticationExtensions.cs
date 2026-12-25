using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Api.Framework.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using NewWords.Api.Repositories;
using NewWords.Api.Services;

namespace NewWords.Api.Extensions;

public static class JwtAuthenticationExtensions
{
    public static void AddJwtAuthentication(this IServiceCollection services, JwtConfig jwtConfig)
    {
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwtConfig.Issuer,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtConfig.SymmetricSecurityKey)),
                ValidateAudience = false,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            };
            options.Events = new JwtBearerEvents { OnTokenValidated = RequireCurrentSessionAsync };
        });

        JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();
    }

    /// <summary>
    /// Rejects a valid token whose account is gone or whose session has ended. Clients sign out on
    /// 401, so a database error must propagate instead of failing authentication: an outage would
    /// sign out every user.
    /// </summary>
    private static async Task RequireCurrentSessionAsync(TokenValidatedContext context)
    {
        if (!int.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            context.Fail("The token has no numeric user id.");
            return;
        }

        var userRepository = context.HttpContext.RequestServices.GetRequiredService<IUserRepository>();
        var user = await userRepository.GetFirstOrDefaultAsync(
            account => account.Id == userId && account.DeletedAt == null);
        if (user == null)
        {
            context.Fail("The account no longer exists.");
            return;
        }

        if (!SessionClaims.IsCurrent(context.Principal!, user))
        {
            context.Fail("The session has ended.");
        }
    }
}
