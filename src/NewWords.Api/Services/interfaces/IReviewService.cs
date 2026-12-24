using NewWords.Api.Models.DTOs.Vocabulary;

namespace NewWords.Api.Services.interfaces
{
    public interface IReviewService
    {
        Task<DueReviewResponse> GetDueAsync(int userId, string? localTimezone);
        Task<WordReviewState> GradeAsync(int userId, long wordExplanationId, string? grade, string? localTimezone);
    }
}
