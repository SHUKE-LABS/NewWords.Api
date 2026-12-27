using Api.Framework;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class AccountService(
        IUserRepository userRepository,
        IRepositoryBase<UserExternalLogin> externalLoginRepository,
        IGoogleIdTokenVerifier googleIdTokenVerifier,
        IAppleIdTokenVerifier appleIdTokenVerifier,
        TimeProvider timeProvider) : IAccountService
    {
        public async Task<bool> UpdateUserLanguagesAsync(long userId, UpdateLanguagesRequestDto updateDto)
        {
            var nativeLanguage = updateDto.NativeLanguage;
            var learningLanguage = updateDto.LearningLanguage;

            // Only these columns: writing a whole row that was read earlier could undo a password reset.
            var updatedRows = await userRepository.UpdateAsync(
                _ => new User
                {
                    NativeLanguage = nativeLanguage,
                    CurrentLearningLanguage = learningLanguage,
                    LanguageSetupCompleted = true,
                },
                user => user.Id == userId);
            return updatedRows == 1;
        }

        public async Task<bool> SignOutEverywhereAsync(long userId)
        {
            var updatedRows = await userRepository.UpdateAsync(
                user => new User { SessionVersion = user.SessionVersion + 1 },
                candidate => candidate.Id == userId && candidate.DeletedAt == null);
            return updatedRows == 1;
        }

        public async Task SetFirstPasswordAsync(int userId, SetPasswordRequest request)
        {
            var passwordProblem = PasswordResetService.FindPasswordProblem(request.NewPassword);
            if (passwordProblem != null)
            {
                throw new BusinessException(passwordProblem);
            }

            var user = await userRepository.GetFirstOrDefaultAsync(
                           candidate => candidate.Id == userId && candidate.DeletedAt == null)
                       ?? throw new BusinessException("Account not found.");
            if (!string.IsNullOrWhiteSpace(user.PasswordHash))
            {
                throw PasswordAlreadySet();
            }

            await EnsureLinkedIdTokenAsync(userId, request.Provider, request.IdToken);

            var passwordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword, workFactor: 11);
            var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            // The password can have been set since the read above; this condition keeps it.
            var updatedRows = await userRepository.UpdateAsync(
                _ => new User { PasswordHash = passwordHash, UpdatedAt = now },
                candidate => candidate.Id == userId &&
                             candidate.PasswordHash == string.Empty &&
                             candidate.DeletedAt == null);
            if (updatedRows != 1)
            {
                throw PasswordAlreadySet();
            }
        }

        private async Task EnsureLinkedIdTokenAsync(int userId, string? provider, string? idToken)
        {
            var subject = await VerifySubjectAsync(provider, idToken);
            if (string.IsNullOrWhiteSpace(subject) ||
                await externalLoginRepository.GetFirstOrDefaultAsync(
                    login => login.UserId == userId &&
                             login.Provider == provider &&
                             login.ProviderSubject == subject) == null)
            {
                throw new BusinessException(
                    "Your identity could not be confirmed. Please sign in again with the Google or Apple " +
                    "account that you use for NewWords.",
                    AuthConstants.IdentityNotConfirmedErrorCode);
            }
        }

        /// <summary>
        /// Returns the subject of a valid token, or null for an invalid token or an unknown provider.
        /// Other failures, such as an unreachable provider, propagate: they say nothing about the token.
        /// </summary>
        private async Task<string?> VerifySubjectAsync(string? provider, string? idToken)
        {
            if (string.IsNullOrWhiteSpace(idToken))
            {
                return null;
            }

            try
            {
                return provider switch
                {
                    GoogleAuthService.Provider => (await googleIdTokenVerifier.VerifyAsync(idToken)).Subject,
                    AppleAuthService.Provider => (await appleIdTokenVerifier.VerifyAsync(idToken)).Subject,
                    _ => null,
                };
            }
            catch (BusinessException)
            {
                return null;
            }
        }

        private static BusinessException PasswordAlreadySet()
        {
            return new BusinessException(
                "This account already has a password.", AuthConstants.PasswordAlreadySetErrorCode);
        }
    }
}
