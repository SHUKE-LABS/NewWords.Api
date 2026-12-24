namespace NewWords.Api.Constants
{
    /// <summary>
    /// Constants for password login (issue #134) and password reset (issue #142).
    /// </summary>
    public static class AuthConstants
    {
        /// <summary>
        /// Business error code returned when an account has used up the hourly limit for failed
        /// password logins. Follows the 4290x series alongside <see cref="EntitlementConstants"/>.
        /// </summary>
        public const int FailedLoginLimitExceededErrorCode = 42906;

        /// <summary>
        /// Default maximum number of failed password logins per account within a rolling 1-hour
        /// window.
        /// </summary>
        public const int DefaultFailedLoginLimitPerHour = 10;

        /// <summary>
        /// Configuration key (Redis/ConfigManager or appsettings) for the per-account hourly limit
        /// on failed password logins. Tunable without redeploy.
        /// </summary>
        public const string FailedLoginLimitConfigKey = "Auth:FailedLoginLimitPerHour";

        /// <summary>
        /// Default maximum number of password-reset mails per account within a rolling 1-hour window.
        /// </summary>
        public const int DefaultPasswordResetRequestLimitPerHour = 3;

        /// <summary>
        /// Configuration key (Redis/ConfigManager or appsettings) for the per-account hourly limit
        /// on password-reset mails. Tunable without redeploy.
        /// </summary>
        public const string PasswordResetRequestLimitConfigKey = "Auth:PasswordResetRequestLimitPerHour";

        /// <summary>Shortest password accepted at registration and password reset.</summary>
        public const int MinPasswordLength = 6;
    }
}
