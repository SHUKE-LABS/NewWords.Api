using Api.Framework;
using Api.Framework.Models;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Helpers;
using NewWords.Api.Models.DTOs.Stories;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using LLM;

namespace NewWords.Api.Services
{
    public class StoryService(
        ISqlSugarClient db,
        IUserRepository userRepository,
        ILanguageService languageService,
        IConfigurationService configurationService,
        ILogger<StoryService> logger,
        IRepositoryBase<Story> storyRepository,
        IRepositoryBase<StoryWord> storyWordRepository,
        IRepositoryBase<UserFavoriteStory> userFavoriteStoryRepository,
        IRepositoryBase<UserStoryRead> userStoryReadRepository,
        IRepositoryBase<UserStoryProgress> storyProgressRepository,
        IStoryGenerationRateLimiter generationRateLimiter)
        : IStoryService
    {
        private const string WordSeparator = ", ";

        public async Task<PageData<StoryDto>> GetUserStoriesAsync(int userId, int pageSize, int pageNumber)
        {
            RefAsync<int> totalCount = 0;
            var storyDtos = await db.Queryable<Story>()
                .LeftJoin<UserFavoriteStory>((s, ufs) => s.Id == ufs.StoryId && ufs.UserId == userId)
                .LeftJoin<UserStoryRead>((s, ufs, usr) => s.Id == usr.StoryId && usr.UserId == userId)
                .Where(s => s.UserId == userId)
                .OrderBy(s => s.CreatedAt, OrderByType.Desc)
                .OrderBy(s => s.Id, OrderByType.Desc)
                .Select((s, ufs, usr) => new StoryDto
                {
                    Id = s.Id,
                    UserId = s.UserId,
                    Content = s.Content,
                    StoryWords = s.StoryWords,
                    LearningLanguage = s.LearningLanguage,
                    FirstReadAt = usr.Id != 0 ? usr.FirstReadAt : (long?)null,
                    FavoriteCount = s.FavoriteCount,
                    IsFavorited = ufs.Id != 0,
                    ProviderModelName = s.ProviderModelName,
                    CreatedAt = s.CreatedAt
                })
                .ToPageListAsync(pageNumber, pageSize, totalCount);

            return new PageData<StoryDto>
            {
                DataList = storyDtos,
                TotalCount = totalCount,
                PageIndex = pageNumber,
                PageSize = pageSize
            };
        }

        public async Task<PageData<StoryDto>> GetStorySquareAsync(int userId, int pageSize, int pageNumber)
        {
            var user = await userRepository.GetByIdAsync(userId);
            if (user == null || string.IsNullOrWhiteSpace(user.CurrentLearningLanguage))
            {
                return new PageData<StoryDto>
                {
                    DataList = new List<StoryDto>(),
                    TotalCount = 0,
                    PageIndex = pageNumber,
                    PageSize = pageSize
                };
            }

            var currentLearningLanguage = user.CurrentLearningLanguage;
            var nativeLanguage = user.NativeLanguage;
            RefAsync<int> totalCount = 0;
            // MappingColumn emits the SQL fragment passed as its second argument. The
            // inner Stories query has no alias, while the correlated outer query uses `s`.
            var storyDtos = await db.Queryable<Story>()
                .LeftJoin<UserFavoriteStory>((s, ufs) => s.Id == ufs.StoryId && ufs.UserId == userId)
                .LeftJoin<UserStoryRead>((s, ufs, usr) => s.Id == usr.StoryId && usr.UserId == userId)
                .Where(s => s.UserId != userId && s.LearningLanguage == currentLearningLanguage)
                .Where(s => !SqlFunc.Subqueryable<Story>()
                    .Where(ownerStory => ownerStory.UserId == userId &&
                                         ownerStory.LearningLanguage == s.LearningLanguage &&
                                         SqlFunc.MappingColumn(ownerStory.StoryWords, "HEX(StoryWords)") ==
                                         SqlFunc.MappingColumn(s.StoryWords, "HEX(s.StoryWords)"))
                    .Any())
                .Where(s => !SqlFunc.Subqueryable<Story>()
                    .Where(otherStory => otherStory.UserId != userId &&
                                         otherStory.LearningLanguage == s.LearningLanguage &&
                                         SqlFunc.MappingColumn(otherStory.StoryWords, "HEX(StoryWords)") ==
                                         SqlFunc.MappingColumn(s.StoryWords, "HEX(s.StoryWords)") &&
                                         (SqlFunc.IIF(otherStory.NativeLanguage == nativeLanguage, 1, 0) >
                                              SqlFunc.IIF(s.NativeLanguage == nativeLanguage, 1, 0) ||
                                          (SqlFunc.IIF(otherStory.NativeLanguage == nativeLanguage, 1, 0) ==
                                               SqlFunc.IIF(s.NativeLanguage == nativeLanguage, 1, 0) &&
                                           (otherStory.FavoriteCount > s.FavoriteCount ||
                                            (otherStory.FavoriteCount == s.FavoriteCount &&
                                             (otherStory.CreatedAt > s.CreatedAt ||
                                              (otherStory.CreatedAt == s.CreatedAt && otherStory.Id > s.Id)))))))
                    .Any())
                .OrderBy(s => s.FavoriteCount, OrderByType.Desc)
                .OrderBy(s => s.CreatedAt, OrderByType.Desc)
                .OrderBy(s => s.Id, OrderByType.Desc)
                .Select((s, ufs, usr) => new StoryDto
                {
                    Id = s.Id,
                    UserId = s.UserId,
                    Content = s.Content,
                    StoryWords = s.StoryWords,
                    LearningLanguage = s.LearningLanguage,
                    FirstReadAt = usr.Id != 0 ? usr.FirstReadAt : (long?)null,
                    FavoriteCount = s.FavoriteCount,
                    IsFavorited = ufs.Id != 0,
                    ProviderModelName = s.ProviderModelName,
                    CreatedAt = s.CreatedAt
                })
                .ToPageListAsync(pageNumber, pageSize, totalCount);

            return new PageData<StoryDto>
            {
                DataList = storyDtos,
                TotalCount = totalCount,
                PageIndex = pageNumber,
                PageSize = pageSize
            };
        }

        public async Task<PageData<StoryDto>> GetUserFavoriteStoriesAsync(int userId, int pageSize, int pageNumber)
        {
            RefAsync<int> totalCount = 0;
            var storyDtos = await db.Queryable<Story>()
                .InnerJoin<UserFavoriteStory>((s, ufs) => s.Id == ufs.StoryId)
                .LeftJoin<UserStoryRead>((s, ufs, usr) => s.Id == usr.StoryId && usr.UserId == userId)
                .Where((s, ufs) => ufs.UserId == userId)
                .OrderBy((s, ufs) => ufs.CreatedAt, OrderByType.Desc)
                .OrderBy((s, ufs) => ufs.Id, OrderByType.Desc)
                .Select((s, ufs, usr) => new StoryDto
                {
                    Id = s.Id,
                    UserId = s.UserId,
                    Content = s.Content,
                    StoryWords = s.StoryWords,
                    LearningLanguage = s.LearningLanguage,
                    FirstReadAt = usr.Id != 0 ? usr.FirstReadAt : (long?)null,
                    FavoriteCount = s.FavoriteCount,
                    IsFavorited = true, // Always true since we're querying user's favorites
                    ProviderModelName = s.ProviderModelName,
                    CreatedAt = s.CreatedAt
                })
                .ToPageListAsync(pageNumber, pageSize, totalCount);

            return new PageData<StoryDto>
            {
                DataList = storyDtos,
                TotalCount = totalCount,
                PageIndex = pageNumber,
                PageSize = pageSize
            };
        }

        public async Task MarkStoryAsReadAsync(int userId, long storyId)
        {
            // Check if story exists (remove ownership restriction)
            var story = await storyRepository.GetFirstOrDefaultAsync(s => s.Id == storyId);
            if (story == null)
            {
                logger.LogWarning($"Story not found - StoryId: {storyId}");
                return;
            }

            // Check if user has already read this story
            var existingRead = await userStoryReadRepository.GetFirstOrDefaultAsync(
                usr => usr.UserId == userId && usr.StoryId == storyId);

            if (existingRead == null)
            {
                // Create new read record
                var userStoryRead = new UserStoryRead
                {
                    UserId = userId,
                    StoryId = storyId,
                    FirstReadAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                };
                
                await userStoryReadRepository.InsertAsync(userStoryRead);
                logger.LogInformation($"Story marked as read - StoryId: {storyId}, UserId: {userId}");
            }
        }

        public async Task<bool> ToggleFavoriteAsync(int userId, long storyId)
        {
            try
            {
                await db.AsTenant().BeginTranAsync();

                var story = await storyRepository.GetFirstOrDefaultAsync(s => s.Id == storyId);
                if (story == null)
                {
                    logger.LogWarning($"Story not found for favorite toggle - StoryId: {storyId}");
                    await db.AsTenant().RollbackTranAsync();
                    return false;
                }

                // Check if user has already favorited this story
                var existingFavorite = await userFavoriteStoryRepository.GetFirstOrDefaultAsync(
                    ufs => ufs.UserId == userId && ufs.StoryId == storyId);

                bool isFavorited;
                if (existingFavorite != null)
                {
                    // Remove favorite
                    await userFavoriteStoryRepository.DeleteAsync(existingFavorite);
                    story.FavoriteCount = Math.Max(0, story.FavoriteCount - 1);
                    isFavorited = false;
                    logger.LogInformation($"Story unfavorited - StoryId: {storyId}, UserId: {userId}");
                }
                else
                {
                    // Add favorite
                    var newFavorite = new UserFavoriteStory
                    {
                        UserId = userId,
                        StoryId = storyId,
                        CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    };
                    await userFavoriteStoryRepository.InsertAsync(newFavorite);
                    story.FavoriteCount++;
                    isFavorited = true;
                    logger.LogInformation($"Story favorited - StoryId: {storyId}, UserId: {userId}");
                }

                await storyRepository.UpdateAsync(story);
                await db.AsTenant().CommitTranAsync();

                return isFavorited;
            }
            catch (Exception ex)
            {
                await db.AsTenant().RollbackTranAsync();
                logger.LogError(ex, $"Error toggling favorite for StoryId: {storyId}, UserId: {userId}");
                throw;
            }
        }

        public async Task<List<Story>> GenerateStoryWithWordsAsync(int userId, List<string>? customWords = null, string? learningLanguage = null)
        {
            try
            {
                // Get user information
                var user = await db.Queryable<User>().FirstAsync(u => u.Id == userId);
                if (user == null)
                {
                    logger.LogWarning($"User not found - UserId: {userId}");
                    return new List<Story>();
                }

                // Determine the target language
                var targetLanguage = learningLanguage ?? user.CurrentLearningLanguage;

                // Prepare word list for story generation
                List<string> wordsForStory;
                List<NewWord>? recentWords = null;
                UserStoryProgress? progress = null;

                if (customWords != null && customWords.Any())
                {
                    // Use custom words provided by user (don't limit to MaxWordsPerStory here - let batch generation handle it)
                    wordsForStory = customWords.Where(w => !string.IsNullOrWhiteSpace(w))
                        .Select(w => w.Trim())
                        .ToList();

                    // Defense in depth: cap the number of custom words so a single request
                    // cannot trigger an unbounded number of sequential LLM calls. The primary
                    // guard is the [MaxLength] validation on GenerateStoryRequest.Words (400);
                    // this backstops callers that bypass model validation.
                    if (wordsForStory.Count > StoryConstants.MaxCustomWordsPerRequest)
                    {
                        logger.LogWarning(
                            "Rejecting story generation for user {UserId}: {WordCount} custom words exceeds the cap of {Cap}.",
                            userId, wordsForStory.Count, StoryConstants.MaxCustomWordsPerRequest);
                        return new List<Story>();
                    }
                }
                else
                {
                    // Use recent vocabulary words
                    progress = await GetStoryProgressAsync(userId, user.CurrentLearningLanguage);
                    recentWords = await GetUserWordsAddedSinceAsync(
                        userId, user.CurrentLearningLanguage, progress?.LastStoryGenerationAt ?? 0);
                    if (recentWords.Count < StoryConstants.MinWordsForStory)
                    {
                        logger.LogInformation($"User {userId} doesn't have enough recent words for story generation. Found: {recentWords.Count}");
                        return new List<Story>();
                    }
                    wordsForStory = recentWords.Select(w => w.WordText).ToList();
                }

                if (wordsForStory.Count == 0)
                {
                    logger.LogInformation($"No valid words found for story generation for user {userId}");
                    return new List<Story>();
                }

                if (!generationRateLimiter.TryAcquire(userId))
                {
                    logger.LogInformation("Story generation rate limit exceeded for user {UserId}", userId);
                    throw new BusinessException(
                        "Too many story requests. Please try again later.",
                        StoryConstants.GenerationRateLimitExceededErrorCode);
                }

                List<Story> generatedStories;
                if (recentWords != null)
                {
                    logger.LogInformation($"Starting manual generation with recent words for user {userId}");
                    generatedStories = await GenerateStoriesFromNewWordsAsync(user, progress, recentWords, targetLanguage);
                }
                else
                {
                    (generatedStories, _) = await GenerateStoriesFromWordBatchesAsync(
                        userId,
                        wordsForStory,
                        targetLanguage,
                        user.NativeLanguage);
                }

                logger.LogInformation($"Manual story generation completed for user {userId}: {generatedStories.Count} stories generated (using {(recentWords != null ? "recent words" : "custom words")})");

                if (generatedStories.Count == 0)
                {
                    throw new BusinessException("Could not generate a story right now. Please try again.");
                }

                return generatedStories;
            }
            catch (Exception ex) when (ex is not BusinessException)
            {
                logger.LogError(ex, $"Error generating stories for user {userId}");
                return new List<Story>();
            }
        }

        public async Task<List<Story>> GenerateMultipleStoriesForUserAsync(int userId)
        {
            try
            {
                // Get user information
                var user = await db.Queryable<User>().FirstAsync(u => u.Id == userId);
                if (user == null)
                {
                    logger.LogWarning($"User not found - UserId: {userId}");
                    return new List<Story>();
                }

                // Get words added since last story generation
                var progress = await GetStoryProgressAsync(userId, user.CurrentLearningLanguage);
                var newWords = await GetUserWordsAddedSinceAsync(
                    userId, user.CurrentLearningLanguage, progress?.LastStoryGenerationAt ?? 0);

                if (newWords.Count < StoryConstants.MinRecentWordsForAutomaticGeneration)
                {
                    logger.LogInformation($"User {userId} doesn't have enough new words for automatic story generation. Found: {newWords.Count}");
                    return new List<Story>();
                }

                logger.LogInformation($"Starting automatic generation of {newWords.Count} words for user {userId}");
                var generatedStories = await GenerateStoriesFromNewWordsAsync(
                    user, progress, newWords, user.CurrentLearningLanguage);

                logger.LogInformation($"Automatic story generation completed for user {userId}: {generatedStories.Count} stories generated");
                return generatedStories;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, $"Error generating multiple stories for user {userId}");
                return new List<Story>();
            }
        }

        public async Task GenerateStoriesForEligibleUsersAsync()
        {
            try
            {
                // Get users who have new words since their last story generation
                var eligibleUsers = await db.Queryable<User>()
                    .Where(u => SqlFunc.Subqueryable<UserWord>()
                        .InnerJoin<WordExplanation>((uw, we) => uw.WordExplanationId == we.Id)
                        .LeftJoin<UserStoryProgress>((uw, we, progress) =>
                            progress.UserId == uw.UserId && progress.LearningLanguage == we.LearningLanguage)
                        .Where((uw, we, progress) => uw.UserId == u.Id &&
                                                     uw.CreatedAt > SqlFunc.IsNull(progress.LastStoryGenerationAt, 0) &&
                                                     we.LearningLanguage == u.CurrentLearningLanguage)
                        .Count() >= StoryConstants.MinRecentWordsForAutomaticGeneration)
                    .ToListAsync();

                logger.LogInformation($"Found {eligibleUsers.Count} eligible users for story generation");

                foreach (var user in eligibleUsers)
                {
                    try
                    {
                        await GenerateMultipleStoriesForUserAsync(user.Id);
                        // Add delay between users to respect API rate limits
                        await Task.Delay(2000);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, $"Failed to generate stories for user {user.Id}");
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in batch story generation");
            }
        }

        private async Task<UserStoryProgress?> GetStoryProgressAsync(int userId, string learningLanguage)
        {
            return await storyProgressRepository.GetFirstOrDefaultAsync(
                p => p.UserId == userId && p.LearningLanguage == learningLanguage);
        }

        /// <summary>
        /// Gets the words in <paramref name="learningLanguage"/> that the user added after
        /// <paramref name="sinceTimestamp"/>, oldest first. A word linked through several UserWords
        /// rows is dated by its newest one, so moving the progress back to a later word does not
        /// make it eligible again.
        /// </summary>
        private async Task<List<NewWord>> GetUserWordsAddedSinceAsync(
            int userId, string learningLanguage, long sinceTimestamp)
        {
            var words = await db.Queryable<WordCollection>()
                .InnerJoin<WordExplanation>((wc, we) => wc.Id == we.WordCollectionId)
                .InnerJoin<UserWord>((wc, we, uw) => we.Id == uw.WordExplanationId)
                .Where((wc, we, uw) => uw.UserId == userId &&
                                       uw.CreatedAt > sinceTimestamp &&
                                       we.LearningLanguage == learningLanguage)
                .GroupBy((wc, we, uw) => new { wc.Id, wc.WordText })
                .Select((wc, we, uw) => new NewWord
                {
                    Id = wc.Id,
                    WordText = wc.WordText,
                    AddedAt = SqlFunc.AggregateMax(uw.CreatedAt)
                })
                .ToListAsync();

            return words.OrderBy(w => w.AddedAt).ThenBy(w => w.Id).ToList();
        }

        /// <summary>
        /// Moves the user's progress to <paramref name="startedAt"/> unless another run has changed it
        /// since <paramref name="progress"/> was read.
        /// </summary>
        /// <returns>False if another run was first, so the words may already be in use</returns>
        private async Task<bool> TryClaimNewWordsAsync(
            int userId, string learningLanguage, UserStoryProgress? progress, long startedAt)
        {
            if (progress != null)
            {
                var previous = progress.LastStoryGenerationAt;
                return await storyProgressRepository.UpdateAsync(
                    _ => new UserStoryProgress { LastStoryGenerationAt = startedAt },
                    p => p.UserId == userId && p.LearningLanguage == learningLanguage &&
                         p.LastStoryGenerationAt == previous) > 0;
            }

            try
            {
                await storyProgressRepository.InsertAsync(new UserStoryProgress
                {
                    UserId = userId,
                    LearningLanguage = learningLanguage,
                    LastStoryGenerationAt = startedAt
                });
                return true;
            }
            catch (Exception ex) when (DuplicateKeyDetector.IsDuplicateKey(ex))
            {
                return false;
            }
        }

        /// <summary>
        /// Generates stories from the user's new words. The progress is saved before generation so
        /// that two runs do not use the same words, and moved back afterwards if some words did not
        /// get a story.
        /// </summary>
        /// <param name="user">User as loaded before generation</param>
        /// <param name="progress">Progress the words were selected with, null if there was none</param>
        /// <param name="newWords">Words in the user's current learning language, oldest first</param>
        /// <param name="storyLanguage">Target language for the stories</param>
        private async Task<List<Story>> GenerateStoriesFromNewWordsAsync(
            User user, UserStoryProgress? progress, List<NewWord> newWords, string storyLanguage)
        {
            var userId = user.Id;
            var wordLanguage = user.CurrentLearningLanguage;
            var startedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!await TryClaimNewWordsAsync(userId, wordLanguage, progress, startedAt))
            {
                logger.LogInformation("Another run is already using the new words of user {UserId}", userId);
                return new List<Story>();
            }

            var (stories, handledWordCount) = await GenerateStoriesFromWordBatchesAsync(
                userId,
                newWords.Select(w => w.WordText).ToList(),
                storyLanguage,
                user.NativeLanguage,
                newWords);

            if (handledWordCount < newWords.Count)
            {
                var restoredTo = stories.Count == 0
                    ? progress?.LastStoryGenerationAt ?? 0
                    : newWords[handledWordCount].AddedAt - 1;

                // Generation can take minutes, so leave the value alone if another run has replaced it.
                var restoredRows = await storyProgressRepository.UpdateAsync(
                    _ => new UserStoryProgress { LastStoryGenerationAt = restoredTo },
                    p => p.UserId == userId && p.LearningLanguage == wordLanguage &&
                         p.LastStoryGenerationAt == startedAt);

                logger.LogWarning(
                    "{WordCount} new words of user {UserId} did not get a story; progress restored: {Restored}",
                    newWords.Count - handledWordCount, userId, restoredRows > 0);
            }

            return stories;
        }

        /// <summary>
        /// Core batch generation method shared by both automatic and manual story generation.
        /// Generates multiple stories from a list of words, handling batching and story creation.
        /// Stops at the first batch that fails.
        /// </summary>
        /// <param name="userId">User ID</param>
        /// <param name="words">List of words to generate stories from</param>
        /// <param name="learningLanguage">Target language for the stories</param>
        /// <param name="newWords">Optional new words for StoryWords relationships</param>
        /// <returns>Generated stories, and how many leading words were handled before a batch failed</returns>
        private async Task<(List<Story> Stories, int HandledWordCount)> GenerateStoriesFromWordBatchesAsync(
            int userId,
            List<string> words,
            string learningLanguage,
            string nativeLanguage,
            List<NewWord>? newWords = null)
        {
            var generatedStories = new List<Story>();
            var handledWordCount = 0;

            if (words.Count == 0)
            {
                return (generatedStories, handledWordCount);
            }

            // Group words into batches for multiple stories
            var wordBatches = CreateWordBatches(words);

            logger.LogInformation($"Generating {wordBatches.Count} stories for user {userId} with {words.Count} words");

            foreach (var rawWordBatch in wordBatches)
            {
                try
                {
                    var wordBatch = NormalizeWordBatch(rawWordBatch);
                    if (wordBatch.Count == 0)
                    {
                        logger.LogInformation("Skipping empty story batch for user {UserId}", userId);
                        handledWordCount += rawWordBatch.Count;
                        continue;
                    }

                    var wordListString = string.Join(WordSeparator, wordBatch);
                    var reusableStory = await FindReusableStoryAsync(
                        userId,
                        learningLanguage,
                        nativeLanguage,
                        wordListString);

                    if (reusableStory != null)
                    {
                        var reusedStory = new Story
                        {
                            UserId = userId,
                            Content = reusableStory.Content,
                            StoryWords = wordListString,
                            LearningLanguage = learningLanguage,
                            NativeLanguage = nativeLanguage,
                            FavoriteCount = 0,
                            ProviderModelName = reusableStory.ProviderModelName,
                            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                        };

                        var reusedStoryId = await storyRepository.InsertReturnIdentityAsync(reusedStory);
                        reusedStory.Id = reusedStoryId;

                        if (newWords != null)
                        {
                            var relatedWords = newWords
                                .Where(w => wordBatch.Contains(w.WordText.Trim(), StringComparer.Ordinal))
                                .ToList();
                            await SaveStoryWordsAsync(reusedStoryId, relatedWords);
                        }

                        generatedStories.Add(reusedStory);
                        handledWordCount += rawWordBatch.Count;
                        logger.LogInformation(
                            "Story batch reused for user {UserId}; SourceStoryId: {SourceStoryId}; Words: {WordList}",
                            userId,
                            reusableStory.Id,
                            wordListString);
                        continue;
                    }

                    // Generate story for this batch
                    var (storyContent, modelName) = await GenerateStoryContentWithWordsAsync(userId, wordBatch, learningLanguage);
                    if (string.IsNullOrWhiteSpace(storyContent))
                    {
                        logger.LogWarning($"Failed to generate story content for user {userId} with words: {string.Join(", ", wordBatch)}");
                        break;
                    }

                    // Create story entity
                    var story = new Story
                    {
                        UserId = userId,
                        Content = storyContent,
                        StoryWords = wordListString,
                        LearningLanguage = learningLanguage,
                        NativeLanguage = nativeLanguage,
                        ProviderModelName = modelName,
                        CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    };

                    // Save story
                    var storyId = await storyRepository.InsertReturnIdentityAsync(story);
                    story.Id = storyId;

                    // Save story-word relationships if new words are provided
                    if (newWords != null)
                    {
                        var relatedWords = newWords
                            .Where(w => wordBatch.Contains(w.WordText.Trim(), StringComparer.Ordinal))
                            .ToList();
                        await SaveStoryWordsAsync(storyId, relatedWords);
                    }

                    generatedStories.Add(story);
                    handledWordCount += rawWordBatch.Count;
                    logger.LogInformation(
                        "Story batch generated for user {UserId}; StoryId: {StoryId}; Words: {WordList}",
                        userId,
                        storyId,
                        wordListString);

                    // Add delay between model calls to respect API rate limits.
                    await Task.Delay(1000);
                }
                catch (Exception ex)
                {
                    logger.LogError(
                        ex,
                        "Failed to generate story for user {UserId} with batch: {WordList}",
                        userId,
                        string.Join(", ", rawWordBatch));
                    break;
                }
            }

            logger.LogInformation($"Generated {generatedStories.Count} stories for user {userId}");
            return (generatedStories, handledWordCount);
        }

        /// <summary>
        /// Splits the words, in order, into one batch per story. A batch ends at
        /// <see cref="StoryConstants.MaxWordsPerStory"/> words, or earlier if the next word would make
        /// the joined text longer than <see cref="StoryConstants.MaxStoryWordsLength"/>.
        /// </summary>
        private static List<List<string>> CreateWordBatches(List<string> words)
        {
            var batches = new List<List<string>>();
            var joinedLength = 0;

            foreach (var word in words)
            {
                var lengthWithWord = joinedLength + WordSeparator.Length + word.Length;
                if (batches.Count == 0 ||
                    batches[^1].Count == StoryConstants.MaxWordsPerStory ||
                    lengthWithWord > StoryConstants.MaxStoryWordsLength)
                {
                    batches.Add([word]);
                    joinedLength = word.Length;
                }
                else
                {
                    batches[^1].Add(word);
                    joinedLength = lengthWithWord;
                }
            }

            return batches;
        }

        private async Task<(string content, string? modelName)> GenerateStoryContentWithWordsAsync(int userId, List<string> words, string learningLanguage)
        {
            try
            {
                // Get user's native language
                var user = await db.Queryable<User>().FirstAsync(u => u.Id == userId);
                if (user == null)
                {
                    logger.LogWarning($"User not found for story generation - UserId: {userId}");
                    return (string.Empty, null);
                }

                var wordList = string.Join(", ", words);
                var languageName = configurationService.GetLanguageName(learningLanguage) ?? "English";
                var nativeLanguageName = configurationService.GetLanguageName(user.NativeLanguage) ?? "Chinese";

                // Use the dedicated story generation method with native language
                var result = await languageService.GetStoryWithFallbackAsync(wordList, languageName, nativeLanguageName);

                if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.Content))
                {
                    return (result.Content, result.ModelName);
                }

                logger.LogError($"AI story generation failed: {result.ErrorMessage}");
                return (string.Empty, null);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in AI story generation");
                return (string.Empty, null);
            }
        }

        private async Task<Story?> FindReusableStoryAsync(
            int userId,
            string learningLanguage,
            string nativeLanguage,
            string wordListString)
        {
            var modelName = configurationService.Agents?.FirstOrDefault()?.ModelName;
            if (string.IsNullOrWhiteSpace(nativeLanguage) || string.IsNullOrWhiteSpace(modelName))
            {
                return null;
            }

            var candidates = await storyRepository.GetListAsync(story =>
                story.UserId != userId &&
                story.LearningLanguage == learningLanguage &&
                story.NativeLanguage == nativeLanguage &&
                story.ProviderModelName == modelName &&
                story.StoryWords == wordListString);

            var matchingCandidates = candidates
                .Where(story => story.UserId != userId &&
                                HasExactReuseKey(story, learningLanguage, nativeLanguage, modelName, wordListString))
                .ToList();
            if (matchingCandidates.Count == 0)
            {
                return null;
            }

            var ownedStories = await storyRepository.GetListAsync(story =>
                story.UserId == userId &&
                story.LearningLanguage == learningLanguage &&
                story.NativeLanguage == nativeLanguage &&
                story.StoryWords == wordListString);
            var ownedContent = ownedStories
                .Where(story => story.UserId == userId &&
                                HasExactLanguageAndWords(story, learningLanguage, nativeLanguage, wordListString))
                .Select(story => story.Content)
                .ToHashSet(StringComparer.Ordinal);

            return matchingCandidates
                .Where(story => !ownedContent.Contains(story.Content))
                .OrderByDescending(story => story.FavoriteCount)
                .ThenByDescending(story => story.CreatedAt)
                .ThenByDescending(story => story.Id)
                .FirstOrDefault();
        }

        private static bool HasExactReuseKey(
            Story story,
            string learningLanguage,
            string nativeLanguage,
            string modelName,
            string wordListString)
        {
            return story.NativeLanguage != null &&
                   HasExactLanguageAndWords(story, learningLanguage, nativeLanguage, wordListString) &&
                   string.Equals(story.ProviderModelName, modelName, StringComparison.Ordinal);
        }

        private static bool HasExactLanguageAndWords(
            Story story,
            string learningLanguage,
            string nativeLanguage,
            string wordListString)
        {
            return string.Equals(story.LearningLanguage, learningLanguage, StringComparison.Ordinal) &&
                   string.Equals(story.NativeLanguage, nativeLanguage, StringComparison.Ordinal) &&
                   string.Equals(NormalizeStoryWords(story.StoryWords), wordListString, StringComparison.Ordinal);
        }

        private static List<string> NormalizeWordBatch(IEnumerable<string> words)
        {
            return words
                .Select(word => word.Trim())
                .Where(word => word.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(word => word, StringComparer.Ordinal)
                .ToList();
        }

        private static string NormalizeStoryWords(string storyWords)
        {
            return string.Join(WordSeparator, NormalizeWordBatch(storyWords.Split(',')));
        }

        private async Task SaveStoryWordsAsync(long storyId, List<NewWord> words)
        {
            var storyWords = words.Select(w => new StoryWord
            {
                StoryId = storyId,
                WordCollectionId = w.Id
            }).ToList();

            foreach (var storyWord in storyWords)
            {
                await storyWordRepository.InsertAsync(storyWord);
            }
        }

        /// <summary>A word the user added since the last story generation.</summary>
        private sealed class NewWord
        {
            public long Id { get; set; }
            public string WordText { get; set; } = string.Empty;
            public long AddedAt { get; set; }
        }
    }
}
