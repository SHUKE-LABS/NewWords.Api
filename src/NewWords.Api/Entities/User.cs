using SqlSugar;

namespace NewWords.Api.Entities
{
    /// <summary>
    /// Represents a user account.
    /// </summary>
    [SugarTable("Users")] // Maps to the "Users" table
    public class User
    {
        /// <summary>
        /// Unique identifier for the user (Primary Key, Auto-Increment).
        /// </summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>
        /// User's email address (Unique, Required). Used for login.
        /// </summary>
        public string Email { get; set; } = string.Empty;

        /// <summary>
        /// Whether the user has verified ownership of the email address (0 or 1).
        /// </summary>
        [SugarColumn(IsNullable = false)]
        public int EmailVerified { get; set; }

        public string Salt { get; init; } = string.Empty;
        public string Gravatar { get; init; } = string.Empty;

        /// <summary>
        /// Hashed password for the user (Required).
        /// </summary>
        [SugarColumn(IsNullable = false)]
        public string PasswordHash { get; set; } = string.Empty;

        /// <summary>
        /// Must match the version in the user's JWT; raising it ends all existing sessions.
        /// </summary>
        [SugarColumn(IsNullable = false)]
        public int SessionVersion { get; set; }

        /// <summary>
        /// User's native language code (e.g., "zh-CN", "en-US") (Required).
        /// </summary>
        [SugarColumn(IsNullable = false, Length = 10)] // Added length
        public string NativeLanguage { get; set; } = string.Empty;

        /// <summary>
        /// The language the user is currently learning (e.g., "en-US", "zh-CN") (Required).
        /// </summary>
        [SugarColumn(IsNullable = false, Length = 10)] // Added length
        public string CurrentLearningLanguage { get; set; } = string.Empty;

        /// <summary>
        /// Whether the user explicitly completed language setup, independent of the selected codes.
        /// </summary>
        [SugarColumn(IsNullable = false, ColumnDataType = "tinyint(1)")]
        public bool LanguageSetupCompleted { get; set; }

        /// <summary>
        /// Timestamp when the user account was created (Required, Unix timestamp as long).
        /// </summary>
        [SugarColumn(IsNullable = false)]
        public long CreatedAt { get; set; }
        public long? UpdatedAt { get; set; }
        public long? DeletedAt { get; set; }

        /// <summary>
        /// No longer used; story progress is kept per language in <see cref="UserStoryProgress"/>.
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public long? LastStoryGenerationAt { get; set; }
    }
}
