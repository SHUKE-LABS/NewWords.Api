namespace NewWords.Api.Constants
{
    /// <summary>
    /// Constants for password login (issue #134), password reset (issue #142) and the first password
    /// of an account that has none (issue #156).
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

        /// <summary>Shortest password accepted wherever a user chooses one.</summary>
        public const int MinPasswordLength = 6;

        /// <summary>
        /// Business error code returned when the ID token does not prove that the caller owns a Google
        /// or Apple account linked to the signed-in account.
        /// </summary>
        public const int IdentityNotConfirmedErrorCode = 40301;

        /// <summary>
        /// Business error code returned when a first password is sent for an account that already has
        /// a password.
        /// </summary>
        public const int PasswordAlreadySetErrorCode = 40902;
    }
}
