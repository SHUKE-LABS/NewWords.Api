using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class FailedLoginRateLimiter(IConfiguration configuration, TimeProvider timeProvider)
        : HourlyRateLimiter(
            configuration,
            timeProvider,
            AuthConstants.FailedLoginLimitConfigKey,
            AuthConstants.DefaultFailedLoginLimitPerHour), IFailedLoginRateLimiter;
}
