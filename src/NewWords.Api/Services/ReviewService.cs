using NewWords.Api.Exceptions;
using NewWords.Api.Helpers;
using NewWords.Api.Models.DTOs.Vocabulary;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class ReviewService(IUserWordRepository userWordRepository, TimeProvider timeProvider) : IReviewService
    {
        public const int DailyCap = 20;

        public async Task<DueReviewResponse> GetDueAsync(int userId, string? localTimezone)
        {
            var today = ReviewSchedule.ToDateNumber(LocalToday(localTimezone));
            var gradedToday = await userWordRepository.CountGradedOnAsync(userId, today);
            var remaining = Math.Max(0, DailyCap - gradedToday);
            var items = remaining == 0 ? [] : await userWordRepository.GetDueWordsAsync(userId, today, remaining);
            foreach (var item in items)
            {
                VocabularyService.MaterializeSpeechRanges(item);
            }

            return new DueReviewResponse
            {
                DueTodayCount = items.Count,
                GradedTodayCount = gradedToday,
                DailyCap = DailyCap,
                Items = items
            };
        }

        public async Task<WordReviewState> GradeAsync(int userId, long wordExplanationId, string? grade, string? localTimezone)
        {
            var gotIt = grade switch
            {
                "got_it" => true,
                "again" => false,
                _ => throw new BusinessException("Grade must be 'again' or 'got_it'.")
            };
            var today = LocalToday(localTimezone);
            var current = await GetStateAsync(userId, wordExplanationId);
            var (level, nextDue) = ReviewSchedule.Apply(current.ReviewLevel, gotIt, today);

            // No row changes when the word was already graded today; the stored state is the answer either way.
            await userWordRepository.TryApplyGradeAsync(
                userId,
                wordExplanationId,
                current.ReviewLevel,
                level,
                ReviewSchedule.ToDateNumber(nextDue),
                ReviewSchedule.ToDateNumber(today));
            return await GetStateAsync(userId, wordExplanationId);
        }

        private DateOnly LocalToday(string? localTimezone) =>
            ReviewSchedule.Today(timeProvider, VocabularyService._GetTimeZone(localTimezone));

        private async Task<WordReviewState> GetStateAsync(int userId, long wordExplanationId)
        {
            var userWord = await userWordRepository.GetFirstOrDefaultAsync(uw =>
                    uw.UserId == userId && uw.WordExplanationId == wordExplanationId)
                ?? throw new BusinessException("User word not found");
            return new WordReviewState
            {
                WordExplanationId = userWord.WordExplanationId,
                ReviewLevel = userWord.ReviewLevel,
                SeenCount = userWord.SeenCount,
                NextDueDate = userWord.NextDueDate,
                LastGradedDate = userWord.LastGradedDate
            };
        }
    }
}
