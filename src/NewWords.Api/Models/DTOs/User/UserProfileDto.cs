using System.Text.Json.Serialization;

namespace NewWords.Api.Models.DTOs.User
{
    /// <summary>
    /// Data Transfer Object representing a user's profile information.
    /// </summary>
    public class UserProfileDto
    {
        /// <summary>
        /// User's unique identifier.
        /// </summary>
        public long UserId { get; set; }

        /// <summary>
        /// User's email address.
        /// </summary>
        public string Email { get; set; } = string.Empty;

        /// <summary>
        /// Whether the user's email address has been verified (0 or 1).
        /// </summary>
        public int EmailVerified { get; set; }

        /// <summary>
        /// User's native language code (e.g., "zh-CN", "en-US").
        /// </summary>
        public string NativeLanguage { get; set; } = string.Empty;

        /// <summary>
        /// The language the user is currently learning (e.g., "en-US", "zh-CN").
        /// </summary>
        public string CurrentLearningLanguage { get; set; } = string.Empty;

        [JsonPropertyName("languageSetupCompleted")]
        public bool LanguageSetupCompleted { get; set; }

        [JsonPropertyName("hasPassword")]
        public bool HasPassword { get; set; }

        /// <summary>
        /// Timestamp when the user account was created (Unix timestamp as long).
        /// </summary>
        public long CreatedAt { get; set; }
    }
}
