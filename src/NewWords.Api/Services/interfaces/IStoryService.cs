using Api.Framework.Models;
using NewWords.Api.Entities;
using NewWords.Api.Models.DTOs.Stories;

namespace NewWords.Api.Services.interfaces
{
    public interface IStoryService
    {
        /// <summary>
        /// Gets paginated stories for a specific user with favorite status.
        /// </summary>
        Task<PageData<StoryDto>> GetUserStoriesAsync(int userId, int pageSize, int pageNumber);

        /// <summary>
        /// Gets paginated stories from other users for discovery, sorted by popularity.
        /// </summary>
        Task<PageData<StoryDto>> GetStorySquareAsync(int userId, int pageSize, int pageNumber);

        /// <summary>
        /// Gets paginated stories that the user has favorited.
        /// </summary>
        Task<PageData<StoryDto>> GetUserFavoriteStoriesAsync(int userId, int pageSize, int pageNumber);

        /// <summary>
        /// Marks a story as read by setting FirstReadAt timestamp.
        /// Only marks if not already read.
        /// </summary>
        Task MarkStoryAsReadAsync(int userId, long storyId);

        /// <summary>
        /// Toggles favorite status for a story and updates FavoriteCount.
        /// Returns true if favorited, false if unfavorited.
        /// </summary>
        Task<bool> ToggleFavoriteAsync(int userId, long storyId);

        /// <summary>
        /// Generates one or more stories for a user with custom word list or recent vocabulary.
        /// Uses batch generation to create multiple stories if there are many words.
        /// Reuses unseen matching stories before falling back to model generation.
        /// </summary>
        /// <param name="userId">User ID</param>
        /// <param name="customWords">Optional custom word list. If null, uses recent vocabulary.</param>
        /// <param name="learningLanguage">Optional learning language. If null, uses user's current language.</param>
        /// <returns>List of generated stories; empty if there were no usable words</returns>
        /// <exception cref="NewWords.Api.Exceptions.BusinessException">
        /// Words were available but no story could be made, e.g. the AI provider failed.
        /// Recent words stay available for the next call.
        /// </exception>
        Task<List<Story>> GenerateStoryWithWordsAsync(int userId, List<string>? customWords = null, string? learningLanguage = null);

        /// <summary>
        /// Generates multiple stories for a user based on their new vocabulary since last generation.
        /// Each story contains up to MaxWordsPerStory words, fewer if the words are long.
        /// </summary>
        /// <param name="userId">User ID</param>
        /// <returns>
        /// List of generated stories; empty if there were too few new words or generation failed.
        /// Words that did not get a story stay available for the next call.
        /// </returns>
        Task<List<Story>> GenerateMultipleStoriesForUserAsync(int userId);

        /// <summary>
        /// Batch generates stories for all eligible users (used by cron job).
        /// </summary>
        Task GenerateStoriesForEligibleUsersAsync();
    }
}
