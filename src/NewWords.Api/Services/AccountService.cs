using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class AccountService : IAccountService
    {
        private readonly Repositories.IUserRepository _userRepository;

        public AccountService(Repositories.IUserRepository userRepository)
        {
            _userRepository = userRepository;
        }

        public async Task<bool> UpdateUserLanguagesAsync(long userId, UpdateLanguagesRequestDto updateDto)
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

            // Update language fields
            user.NativeLanguage = updateDto.NativeLanguage;
            user.CurrentLearningLanguage = updateDto.LearningLanguage;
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
