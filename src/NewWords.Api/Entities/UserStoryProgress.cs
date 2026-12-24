using SqlSugar;

namespace NewWords.Api.Entities
{
    /// <summary>
    /// How far a user's words in one learning language have been used for stories.
    /// No row, or 0, means that none have been used.
    /// </summary>
    [SugarTable("UserStoryProgress")]
    public class UserStoryProgress
    {
        [SugarColumn(IsPrimaryKey = true)]
        public int UserId { get; set; }

        [SugarColumn(IsPrimaryKey = true, Length = 20)]
        public string LearningLanguage { get; set; } = string.Empty;

        /// <summary>
        /// Unix seconds. Words added after this time have not been used for a story.
        /// </summary>
        [SugarColumn(IsNullable = false)]
        public long LastStoryGenerationAt { get; set; }
    }
}
