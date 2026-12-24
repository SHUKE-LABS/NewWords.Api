using Api.Framework;
using NewWords.Api.Entities;
using NewWords.Api.Enums;

namespace NewWords.Api.Repositories
{
    public interface IUserWordRepository : IRepositoryBase<UserWord>
    {
        Task<UserWord?> GetByUserAndWordIdAsync(long userId, int wordId);
        Task<List<UserWord>> GetUserWordsAsync(long userId, FamiliarityLevel? status, int page, int pageSize);
        Task<int> GetUserWordsCountAsync(long userId, FamiliarityLevel? status);

        /// <summary>Counts the user's words graded on the given user-local date (yyyyMMdd).</summary>
        Task<int> CountGradedOnAsync(int userId, int today);

        /// <summary>The user's due words with their review state, longest overdue first.</summary>
        Task<List<WordExplanation>> GetDueWordsAsync(int userId, int today, int take);

        /// <summary>
        /// Applies one grade unless the word was already graded today or its level moved since it
        /// was read. Writes only the review columns. Returns the number of rows changed.
        /// </summary>
        Task<int> TryApplyGradeAsync(int userId, long wordExplanationId, int expectedLevel, int newLevel, int nextDueDate, int today);

        /// <summary>Sets only UpdatedAt, so a concurrent grade is never overwritten.</summary>
        Task TouchAsync(long id, long updatedAt);

        /// <summary>Sets only the linked explanation and UpdatedAt, so a concurrent grade is never overwritten.</summary>
        Task SwitchExplanationAsync(long id, long wordExplanationId, long updatedAt);
    }
}
