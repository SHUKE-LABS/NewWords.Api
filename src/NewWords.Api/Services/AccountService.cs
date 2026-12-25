using NewWords.Api.Entities;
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
            var nativeLanguage = updateDto.NativeLanguage;
            var learningLanguage = updateDto.LearningLanguage;

            // Only these columns: writing a whole row that was read earlier could undo a password reset.
            var updatedRows = await _userRepository.UpdateAsync(
                _ => new User
                {
                    NativeLanguage = nativeLanguage,
                    CurrentLearningLanguage = learningLanguage,
                    LanguageSetupCompleted = true,
                },
                user => user.Id == userId);
            return updatedRows == 1;
        }
    }
}
