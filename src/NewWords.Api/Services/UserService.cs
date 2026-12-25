using NewWords.Api.Entities;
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
            var nativeLanguage = updateDto.NativeLanguage;
            var learningLanguage = updateDto.CurrentLearningLanguage;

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
