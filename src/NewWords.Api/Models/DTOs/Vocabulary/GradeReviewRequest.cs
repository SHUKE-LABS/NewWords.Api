namespace NewWords.Api.Models.DTOs.Vocabulary
{
    /// <summary>
    /// One review grade for a word in the user's list.
    /// </summary>
    public class GradeReviewRequest
    {
        public long WordExplanationId { get; set; }

        /// <summary>
        /// "again" or "got_it".
        /// </summary>
        public string? Grade { get; set; }

        /// <summary>
        /// The user's local timezone (e.g., "America/New_York"), which decides what "today" is.
        /// </summary>
        public string? LocalTimezone { get; set; }
    }
}
