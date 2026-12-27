using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Models.DTOs.User;

namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Interface for account management services.
    /// </summary>
    public interface IAccountService
    {
        /// <summary>
        /// Updates the language preferences for a specific user.
        /// </summary>
        /// <param name="userId">The ID of the user whose languages to update.</param>
        /// <param name="updateDto">The language data to update.</param>
        /// <returns>True if the update was successful, false otherwise (e.g., user not found).</returns>
        Task<bool> UpdateUserLanguagesAsync(long userId, UpdateLanguagesRequestDto updateDto);

        /// <summary>
        /// Ends all sessions of a user: every JWT issued before is rejected.
        /// </summary>
        /// <param name="userId">The ID of the user to sign out.</param>
        /// <returns>True if the sessions were ended, false if the account no longer exists.</returns>
        Task<bool> SignOutEverywhereAsync(long userId);

        /// <summary>
        /// Sets the first password of an account that has none; it never replaces a password. Throws a
        /// business exception when the new password is not accepted, the ID token does not belong to a
        /// login linked to this account, or the account already has a password.
        /// </summary>
        /// <param name="userId">The ID of the signed-in user.</param>
        /// <param name="request">The new password and the ID token that confirms it.</param>
        Task SetFirstPasswordAsync(int userId, SetPasswordRequest request);
    }
}