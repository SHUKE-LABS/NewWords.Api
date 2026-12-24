using NewWords.Api.Entities;

namespace NewWords.Api.Models.DTOs.Vocabulary
{
    /// <summary>
    /// Today's review queue on the user's local calendar.
    /// </summary>
    public class DueReviewResponse
    {
        /// <summary>
        /// Words left to review today: all due words, limited to what remains of the daily cap.
        /// Always the length of <see cref="Items"/>.
        /// </summary>
        public int DueTodayCount { get; set; }

        /// <summary>
        /// Words already graded today.
        /// </summary>
        public int GradedTodayCount { get; set; }

        /// <summary>
        /// Most reviews offered in one day.
        /// </summary>
        public int DailyCap { get; set; }

        /// <summary>
        /// The words to review, longest overdue first.
        /// </summary>
        public List<WordExplanation> Items { get; set; } = new();
    }
}
