using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class PasswordResetRateLimiter(IConfiguration configuration, TimeProvider timeProvider)
        : HourlyRateLimiter(
            configuration,
            timeProvider,
            AuthConstants.PasswordResetRequestLimitConfigKey,
            AuthConstants.DefaultPasswordResetRequestLimitPerHour), IPasswordResetRateLimiter;
}
