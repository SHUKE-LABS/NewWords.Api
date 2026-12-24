using Api.Framework;
using Microsoft.Extensions.Logging;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;
using SqlSugar;

namespace NewWords.Api.Services;

public class AccountDeletionService(
    ISqlSugarClient db,
    IUserRepository userRepository,
    IRepositoryBase<UserSettings> userSettingsRepository,
    IRepositoryBase<QueryHistory> queryHistoryRepository,
    IUserWordRepository userWordRepository,
    IRepositoryBase<UserEntitlement> entitlementRepository,
    IRepositoryBase<StorePurchaseBinding> purchaseBindingRepository,
    IRepositoryBase<EmailVerificationToken> emailVerificationTokenRepository,
    IRepositoryBase<PasswordResetToken> passwordResetTokenRepository,
    IRepositoryBase<UserExternalLogin> userExternalLoginRepository,
    IStoryRepository storyRepository,
    IRepositoryBase<StoryWord> storyWordRepository,
    IRepositoryBase<UserFavoriteStory> favoriteRepository,
    IRepositoryBase<UserStoryRead> storyReadRepository,
    IRepositoryBase<UserStoryProgress> storyProgressRepository,
    IPasswordVerificationService passwordVerificationService,
    IExternalLoginTokenRevocationHook revocationHook,
    ILogger<AccountDeletionService> logger) : IAccountDeletionService
{
    public async Task<bool> DeleteAccountAsync(int userId, DeleteAccountRequest? request = null)
    {
        var user = await userRepository.GetFirstOrDefaultAsync(
            account => account.Id == userId && account.DeletedAt == null);
        if (user == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(user.PasswordHash))
        {
            var password = request?.Password;
            if (string.IsNullOrWhiteSpace(password))
            {
                throw new BusinessException("Password is required to delete this account.");
            }

            if (!await passwordVerificationService.VerifyAsync(user, password))
            {
                throw new BusinessException("Password is incorrect.");
            }
        }

        // The hook runs before local deletion. Provider-specific hooks log non-fatal revocation
        // failures and return, so local deletion is not blocked by Apple's availability.
        await revocationHook.RevokeAsync(user);

        await TransactionHelper.ExecuteInTransactionAsync(db, async () =>
        {
            // The daily generator can already hold a user snapshot; coordinating that background
            // write path with account deletion is outside this endpoint's scope.
            var ownedStories = await storyRepository.GetListAsync(story => story.UserId == userId);
            var ownedStoryIds = ownedStories.Select(story => story.Id).ToArray();

            await storyRepository.DecrementFavoriteCountsForUserAsync(userId);

            await favoriteRepository.DeleteAsync(favorite => favorite.UserId == userId);
            if (ownedStoryIds.Length > 0)
            {
                await favoriteRepository.DeleteAsync(favorite => ownedStoryIds.Contains(favorite.StoryId));
            }

            await storyReadRepository.DeleteAsync(read => read.UserId == userId);
            if (ownedStoryIds.Length > 0)
            {
                await storyReadRepository.DeleteAsync(read => ownedStoryIds.Contains(read.StoryId));
                await storyWordRepository.DeleteAsync(word => ownedStoryIds.Contains(word.StoryId));
                await storyRepository.DeleteAsync(story => ownedStoryIds.Contains(story.Id));
            }

            await storyProgressRepository.DeleteAsync(progress => progress.UserId == userId);
            await userWordRepository.DeleteAsync(word => word.UserId == userId);
            await userSettingsRepository.DeleteAsync(settings => settings.UserId == userId);
            await queryHistoryRepository.DeleteAsync(history => history.UserId == userId);
            await entitlementRepository.DeleteAsync(entitlement => entitlement.UserId == userId);
            await purchaseBindingRepository.DeleteAsync(binding => binding.UserId == userId);
            await emailVerificationTokenRepository.DeleteAsync(token => token.UserId == userId);
            await passwordResetTokenRepository.DeleteAsync(token => token.UserId == userId);
            await userExternalLoginRepository.DeleteAsync(login => login.UserId == userId);

            var userDeleted = await userRepository.DeleteAsync(user);
            if (!userDeleted)
            {
                throw new InvalidOperationException("Account deletion did not remove the user account.");
            }
        }, logger);

        return true;
    }
}
