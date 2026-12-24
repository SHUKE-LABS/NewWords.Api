using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class UserService : IUserService
    {
        private readonly Repositories.IUserRepository _userRepository;

        public UserService(Repositories.IUserRepository userRepository)
        {
            _userRepository = userRepository;
        }

        public async Task<UserProfileDto?> GetUserProfileAsync(long userId)
        {
            var user = await _userRepository.GetByIdAsync(userId);

            if (user == null)
            {
                return null;
            }

            // Map Entity to DTO
            return new UserProfileDto
            {
                UserId = user.Id,
                Email = user.Email,
                EmailVerified = user.EmailVerified,
                NativeLanguage = user.NativeLanguage,
                CurrentLearningLanguage = user.CurrentLearningLanguage,
                LanguageSetupCompleted = user.LanguageSetupCompleted,
                HasPassword = !string.IsNullOrWhiteSpace(user.PasswordHash),
                CreatedAt = user.CreatedAt
            };
        }

        public async Task<bool> UpdateUserProfileAsync(long userId, UpdateProfileRequestDto updateDto)
        {
            // Find the user first
            var user = await _userRepository.GetByIdAsync(userId);
            if (user == null)
            {
                return false; // User not found
            }

            var originalNativeLanguage = user.NativeLanguage;
            var originalLearningLanguage = user.CurrentLearningLanguage;
            var originalLanguageSetupCompleted = user.LanguageSetupCompleted;

            // Update allowed fields
            user.NativeLanguage = updateDto.NativeLanguage;
            user.CurrentLearningLanguage = updateDto.CurrentLearningLanguage;
            user.LanguageSetupCompleted = true;

            try
            {
                // Update the entity and completion flag together in one write.
                var result = await _userRepository.UpdateAsync(user);
                if (!result)
                {
                    user.NativeLanguage = originalNativeLanguage;
                    user.CurrentLearningLanguage = originalLearningLanguage;
                    user.LanguageSetupCompleted = originalLanguageSetupCompleted;
                }

                return result;
            }
            catch
            {
                user.NativeLanguage = originalNativeLanguage;
                user.CurrentLearningLanguage = originalLearningLanguage;
                user.LanguageSetupCompleted = originalLanguageSetupCompleted;
                throw;
            }
        }
    }
}
