namespace NewWords.Api.Models.DTOs.Vocabulary
{
    /// <summary>
    /// A word's review state for one user. Dates are user-local, yyyyMMdd.
    /// </summary>
    public class WordReviewState
    {
        public long WordExplanationId { get; set; }
        public int ReviewLevel { get; set; }
        public int SeenCount { get; set; }
        public int NextDueDate { get; set; }
        public int? LastGradedDate { get; set; }
    }
}
