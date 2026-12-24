using System.ComponentModel.DataAnnotations;
using NewWords.Api.Constants;

namespace NewWords.Api.Models.DTOs.Auth
{
    /// <summary>
    /// Data Transfer Object for user registration requests.
    /// </summary>
    public class RegisterRequest
    {
        /// <summary>
        /// User's email address. Must be a valid email format.
        /// </summary>
        [Required]
        [EmailAddress]
        [StringLength(255)]
        public string Email { get; set; } = string.Empty;

        /// <summary>
        /// User's chosen password.
        /// </summary>
        [Required]
        [MinLength(AuthConstants.MinPasswordLength)]
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// User's native language code (e.g., "zh-CN", "en-US").
        /// </summary>
        [Required]
        [StringLength(20)]
        public string NativeLanguage { get; set; } = string.Empty;

        /// <summary>
        /// The language the user intends to learn initially (e.g., "en-US", "zh-CN").
        /// </summary>
        [Required]
        [StringLength(20)]
        public string LearningLanguage { get; set; } = string.Empty;
    }
}
