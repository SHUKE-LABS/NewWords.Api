using NewWords.Api.Entities;

namespace NewWords.Api.Models.DTOs.Vocabulary
{
    /// <summary>
    /// Response for a tap-to-explain lookup, carrying the shared explanation and whether it is
    /// already in the current user's vocabulary list.
    /// </summary>
    public class LookupWordResponse
    {
        /// <summary>
        /// The shared word explanation for the requested word and language pair.
        /// </summary>
        public WordExplanation Explanation { get; set; } = new();

        /// <summary>
        /// True when the current user already has this explanation saved in their list.
        /// </summary>
        public bool InMyList { get; set; }
    }
}
