using Api.Framework.Models;
using Api.Framework.Extensions;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using SqlSugar;
using Api.Framework;
using LLM;
using LLM.Models;
using LLM.Services;
using NewWords.Api.Services.interfaces;
using System.Globalization;
using System.Diagnostics;
using NewWords.Api.Constants;
using NewWords.Api.Exceptions;
using NewWords.Api.Helpers;
using NewWords.Api.Models.DTOs.Vocabulary;

namespace NewWords.Api.Services
{
    public class VocabularyService(
        ISqlSugarClient db,
        ILanguageService languageService,
        IConfigurationService configurationService,
        ILogger<VocabularyService> logger,
        IRepositoryBase<WordCollection> wordCollectionRepository,
        IRepositoryBase<WordExplanation> wordExplanationRepository,
        IRepositoryBase<WordLookupForm> wordLookupFormRepository,
        IUserWordRepository userWordRepository,
        IEntitlementService entitlementService,
        IWordLookupRateLimiter lookupRateLimiter,
        IWordAddRateLimiter addRateLimiter,
        TimeProvider timeProvider)
        : IVocabularyService
    {
        // Handles WordExplanation entities

        public async Task<PageData<WordExplanation>> GetUserWordsAsync(int userId, int pageSize, int pageNumber)
        {
            RefAsync<int> totalCount = 0;
            var pagedWords = await db.Queryable<WordExplanation>()
                .RightJoin<UserWord>((we, uw) => we.Id == uw.WordExplanationId)
                .Where((we, uw) => uw.UserId == userId)
                .OrderBy((we, uw) => uw.UpdatedAt, OrderByType.Desc)
                .OrderBy((we, uw) => uw.Id, OrderByType.Desc)
                .Select((we, uw) => new WordExplanation()
                {
                    CreatedAt = uw.CreatedAt,
                    UpdatedAt = uw.UpdatedAt,
                    ReviewLevel = uw.ReviewLevel,
                    SeenCount = uw.SeenCount,
                    NextDueDate = uw.NextDueDate,
                    LastGradedDate = uw.LastGradedDate,
                }, true)
                .ToPageListAsync(pageNumber, pageSize, totalCount);

            foreach (var word in pagedWords)
            {
                MaterializeSpeechRanges(word);
            }

            return new PageData<WordExplanation>
            {
                DataList = pagedWords,
                TotalCount = totalCount,
                PageIndex = pageNumber,
                PageSize = pageSize
            };
        }

        public async Task<WordExplanation> AddUserWordAsync(int userId, string wordText, string learningLanguageCode, string explanationLanguageCode, string? localTimezone = null)
        {
            // Reject a bad timezone before any paid work. Clients that send none get UTC dates.
            var timeZone = string.IsNullOrWhiteSpace(localTimezone) ? TimeZoneInfo.Utc : _GetTimeZone(localTimezone);
            var overallStopwatch = Stopwatch.StartNew();
            var normalizeMs = 0d;
            var userWordMs = 0d;
            var metrics = new ExplanationPipelineMetrics();
            logger.LogInformation("Starting AddUserWordAsync for user {UserId}, word '{WordText}', learning: {LearningLanguage}, explanation: {ExplanationLanguage}",
                userId, wordText, learningLanguageCode, explanationLanguageCode);

            try
            {
                var normalizeStopwatch = Stopwatch.StartNew();
                var wordTextTrimmed = NormalizeWord(wordText);
                var learningLanguageName = configurationService.GetLanguageName(learningLanguageCode)!;
                var explanationLanguageName = configurationService.GetLanguageName(explanationLanguageCode)!;
                normalizeStopwatch.Stop();
                normalizeMs = Math.Round(normalizeStopwatch.Elapsed.TotalMilliseconds, 1);

                var explanation = await FindLocalExplanationAsync(userId, wordTextTrimmed, learningLanguageCode, explanationLanguageCode, metrics);

                // Free-word-cap gate (issue #37). Enforced here — after the explanation for this
                // exact language pair is resolved, before any LLM call — so cost protection holds.
                // Gate on "this add would create a new UserWord for this user", keyed on
                // WordExplanationId to match how _HandleUserWord dedups. A word the user already
                // owns (same explanation) and a cached re-add both resolve to an owned explanation
                // and are exempt; a different language-pair explanation of an owned headword is a
                // distinct WordExplanationId and is correctly gated.
                await EnforceFreeWordCapAsync(userId, explanation?.Id);

                if (explanation == null)
                {
                    if (!addRateLimiter.TryAcquire(userId))
                    {
                        logger.LogInformation("Add-word model call limit exceeded for user {UserId}", userId);
                        throw new BusinessException(
                            "Too many new words added. Please try again later.",
                            VocabularyConstants.AddGenerationRateLimitExceededErrorCode);
                    }

                    explanation = await GenerateAndPersistExplanationAsync(
                        userId,
                        wordTextTrimmed,
                        learningLanguageCode,
                        explanationLanguageCode,
                        learningLanguageName,
                        explanationLanguageName,
                        metrics);
                }

                var userWordStopwatch = Stopwatch.StartNew();
                var userWord = await _HandleUserWord(userId, explanation, timeZone);
                userWordStopwatch.Stop();
                userWordMs = Math.Round(userWordStopwatch.Elapsed.TotalMilliseconds, 1);

                explanation.CreatedAt = userWord.CreatedAt;
                explanation.UpdatedAt = userWord.UpdatedAt;
                explanation.ReviewLevel = userWord.ReviewLevel;
                explanation.SeenCount = userWord.SeenCount;
                explanation.NextDueDate = userWord.NextDueDate;
                explanation.LastGradedDate = userWord.LastGradedDate;
                MaterializeSpeechRanges(explanation);

                overallStopwatch.Stop();
                logger.LogInformation(
                    "AddUserWordAsync timing for user {UserId}, word '{WordText}': normalize_ms={NormalizeMs}, local_word_lookup_ms={LocalWordLookupMs}, local_explanation_lookup_ms={LocalExplanationLookupMs}, llm_total_ms={LlmTotalMs}, canonical_extract_ms={CanonicalExtractMs}, transaction_ms={TransactionMs}, userword_ms={UserWordMs}, total_ms={TotalMs}, model_name={ModelName}, success={Success}, llm_success={LlmSuccess}, used_local_explanation={UsedLocalExplanation}",
                    userId,
                    wordTextTrimmed,
                    normalizeMs,
                    metrics.LocalWordLookupMs,
                    metrics.LocalExplanationLookupMs,
                    metrics.LlmTotalMs,
                    metrics.CanonicalExtractMs,
                    metrics.TransactionMs,
                    userWordMs,
                    Math.Round(overallStopwatch.Elapsed.TotalMilliseconds, 1),
                    metrics.ModelName,
                    true,
                    metrics.LlmSuccess,
                    metrics.UsedLocalExplanation);
                logger.LogInformation("AddUserWordAsync completed successfully in {ElapsedMs}ms for user {UserId}, word '{WordText}'",
                    overallStopwatch.ElapsedMilliseconds, userId, wordTextTrimmed);

                return explanation;
            }
            catch (Exception ex) // Catch exceptions from ExecuteInTransactionAsync or input validation
            {
                overallStopwatch.Stop();
                logger.LogInformation(
                    "AddUserWordAsync timing for user {UserId}, word '{WordText}': normalize_ms={NormalizeMs}, local_word_lookup_ms={LocalWordLookupMs}, local_explanation_lookup_ms={LocalExplanationLookupMs}, llm_total_ms={LlmTotalMs}, canonical_extract_ms={CanonicalExtractMs}, transaction_ms={TransactionMs}, userword_ms={UserWordMs}, total_ms={TotalMs}, model_name={ModelName}, success={Success}, llm_success={LlmSuccess}, used_local_explanation={UsedLocalExplanation}",
                    userId,
                    wordText,
                    normalizeMs,
                    metrics.LocalWordLookupMs,
                    metrics.LocalExplanationLookupMs,
                    metrics.LlmTotalMs,
                    metrics.CanonicalExtractMs,
                    metrics.TransactionMs,
                    userWordMs,
                    Math.Round(overallStopwatch.Elapsed.TotalMilliseconds, 1),
                    metrics.ModelName,
                    false,
                    metrics.LlmSuccess,
                    metrics.UsedLocalExplanation);
                logger.LogError(ex, "AddUserWordAsync failed after {ElapsedMs}ms for user {UserId}, word '{WordText}'",
                    overallStopwatch.ElapsedMilliseconds, userId, wordText);
                throw;
            }
        }

        public async Task<LookupWordResponse> LookupWordAsync(int userId, string wordText, string learningLanguageCode, string explanationLanguageCode)
        {
            var normalizedWord = NormalizeWord(wordText);
            if (string.IsNullOrEmpty(normalizedWord))
            {
                throw new BusinessException("Please enter a valid word.");
            }

            if (!lookupRateLimiter.TryAcquire(userId))
            {
                logger.LogInformation("Word lookup rate limit exceeded for user {UserId}", userId);
                throw new BusinessException(
                    "Too many word lookups. Please try again later.",
                    VocabularyConstants.LookupRateLimitExceededErrorCode);
            }

            var learningLanguageName = configurationService.GetLanguageName(learningLanguageCode)!;
            var explanationLanguageName = configurationService.GetLanguageName(explanationLanguageCode)!;
            var metrics = new ExplanationPipelineMetrics();

            var explanation = await FindLocalExplanationAsync(userId, normalizedWord, learningLanguageCode, explanationLanguageCode, metrics)
                ?? await GenerateAndPersistExplanationAsync(
                    userId,
                    normalizedWord,
                    learningLanguageCode,
                    explanationLanguageCode,
                    learningLanguageName,
                    explanationLanguageName,
                    metrics);

            // Always check ownership against the resolved explanation ID: even on a local miss,
            // canonicalization or a concurrent insert can return an existing row the user owns.
            var inMyList = await userWordRepository.GetFirstOrDefaultAsync(uw =>
                uw.UserId == userId && uw.WordExplanationId == explanation.Id) != null;

            return new LookupWordResponse
            {
                Explanation = explanation,
                InMyList = inMyList
            };
        }

        private async Task<WordExplanation?> FindLocalExplanationAsync(
            int userId,
            string normalizedWord,
            string learningLanguageCode,
            string explanationLanguageCode,
            ExplanationPipelineMetrics metrics)
        {
            var localWordLookupStopwatch = Stopwatch.StartNew();
            var localWord = await wordCollectionRepository.GetFirstOrDefaultAsync(wc => wc.WordText == normalizedWord && wc.DeletedAt == null);
            localWordLookupStopwatch.Stop();
            metrics.LocalWordLookupMs = Math.Round(localWordLookupStopwatch.Elapsed.TotalMilliseconds, 1);

            var localExplanationLookupStopwatch = Stopwatch.StartNew();
            var explanation = localWord == null
                ? null
                : await FindBestExplanationAsync(userId, localWord.Id, learningLanguageCode, explanationLanguageCode);
            explanation ??= await FindExplanationByLookupFormAsync(userId, normalizedWord, learningLanguageCode, explanationLanguageCode);
            localExplanationLookupStopwatch.Stop();
            metrics.LocalExplanationLookupMs = Math.Round(localExplanationLookupStopwatch.Elapsed.TotalMilliseconds, 1);

            if (explanation != null)
            {
                metrics.UsedLocalExplanation = true;
                MaterializeSpeechRanges(explanation);
            }

            return explanation;
        }

        /// <summary>
        /// Follows a form the model corrected before to the canonical word's explanation. Null when
        /// there is no mapping, its word is soft-deleted, or that word has no explanation for the pair.
        /// </summary>
        private async Task<WordExplanation?> FindExplanationByLookupFormAsync(
            int userId,
            string normalizedWord,
            string learningLanguageCode,
            string explanationLanguageCode)
        {
            var mapping = await FindLookupFormAsync(normalizedWord, learningLanguageCode, explanationLanguageCode);
            if (mapping == null)
            {
                return null;
            }

            var canonicalWord = await wordCollectionRepository.GetFirstOrDefaultAsync(wc =>
                wc.Id == mapping.WordCollectionId && wc.DeletedAt == null);
            return canonicalWord == null
                ? null
                : await FindBestExplanationAsync(userId, canonicalWord.Id, learningLanguageCode, explanationLanguageCode);
        }

        /// <summary>
        /// A word can have several explanations: prefer the one in the user's own list, then the newest.
        /// </summary>
        private async Task<WordExplanation?> FindBestExplanationAsync(
            int userId,
            long wordCollectionId,
            string learningLanguageCode,
            string explanationLanguageCode)
        {
            var userWords = await userWordRepository.GetListAsync(uw =>
                uw.UserId == userId && uw.WordCollectionId == wordCollectionId);
            var ownExplanationIds = userWords.Select(uw => uw.WordExplanationId).ToArray();

            var ownExplanation = ownExplanationIds.Length == 0
                ? null
                : await wordExplanationRepository.GetFirstOrDefaultAsync(we =>
                    ownExplanationIds.Contains(we.Id) &&
                    we.LearningLanguage == learningLanguageCode &&
                    we.ExplanationLanguage == explanationLanguageCode);

            return ownExplanation ?? await wordExplanationRepository.GetFirstOrDefaultAsync(we =>
                we.WordCollectionId == wordCollectionId &&
                we.LearningLanguage == learningLanguageCode &&
                we.ExplanationLanguage == explanationLanguageCode, "Id DESC");
        }

        private async Task<WordExplanation> GenerateAndPersistExplanationAsync(
            int userId,
            string normalizedWord,
            string learningLanguageCode,
            string explanationLanguageCode,
            string learningLanguageName,
            string explanationLanguageName,
            ExplanationPipelineMetrics metrics)
        {
            logger.LogInformation("No local explanation found for word '{WordText}', calling AI service", normalizedWord);

            ExplanationResult? aiResult;
            var llmStopwatch = Stopwatch.StartNew();
            try
            {
                aiResult = await InvokeAiServiceAsync(normalizedWord, explanationLanguageName, learningLanguageName);
                llmStopwatch.Stop();
                metrics.LlmTotalMs = Math.Round(llmStopwatch.Elapsed.TotalMilliseconds, 1);
                metrics.LlmSuccess = aiResult?.IsSuccess ?? false;
                metrics.ModelName = aiResult?.ModelName ?? string.Empty;
                logger.LogInformation("AI call completed in {ElapsedMs}ms for word '{WordText}', success: {Success}",
                    llmStopwatch.ElapsedMilliseconds, normalizedWord, metrics.LlmSuccess);
            }
            catch (Exception ex)
            {
                llmStopwatch.Stop();
                metrics.LlmTotalMs = Math.Round(llmStopwatch.Elapsed.TotalMilliseconds, 1);
                logger.LogWarning(ex, "AI call threw after {ElapsedMs}ms for word '{WordText}'; the request will fail",
                    llmStopwatch.ElapsedMilliseconds, normalizedWord);
                aiResult = new ExplanationResult { IsSuccess = false, ErrorMessage = ex.Message };
            }

            var aiSuccess = aiResult != null && aiResult.IsSuccess && !string.IsNullOrWhiteSpace(aiResult.Markdown);
            if (!aiSuccess)
            {
                // Return a real explanation or fail (issue #52). Throw before the transaction opens
                // so nothing at all is persisted -- no placeholder explanation, no word collection
                // entry, no user word.
                logger.LogWarning("AI explanation unavailable for '{WordText}': {ErrorMessage}. Failing the request",
                    normalizedWord, aiResult?.ErrorMessage ?? "empty response");
                throw new BusinessException("Could not generate an explanation for this word right now. Please try again.");
            }

            var canonicalExtractStopwatch = Stopwatch.StartNew();
            var canonicalWord = ExtractCanonicalWordFromMarkdown(aiResult!.Markdown!);
            if (string.IsNullOrWhiteSpace(canonicalWord)) canonicalWord = normalizedWord;
            canonicalExtractStopwatch.Stop();
            metrics.CanonicalExtractMs = Math.Round(canonicalExtractStopwatch.Elapsed.TotalMilliseconds, 1);

            WordExplanation? explanation = null;
            Task PersistAsync() => TransactionHelper.ExecuteInTransactionAsync(db, async () =>
            {
                var wordCollectionId = await EnsureCanonicalWordAsync(canonicalWord);
                explanation = await _HandleExplanation(userId, canonicalWord, learningLanguageCode, explanationLanguageCode, wordCollectionId, aiResult);
                if (NormalizeWord(canonicalWord) != normalizedWord)
                {
                    await RememberLookupFormAsync(normalizedWord, learningLanguageCode, explanationLanguageCode, wordCollectionId);
                }
            }, logger);

            var transactionStopwatch = Stopwatch.StartNew();
            try
            {
                try
                {
                    await PersistAsync();
                }
                catch (Exception ex) when (DuplicateKeyDetector.IsDuplicateKey(ex))
                {
                    // A concurrent request committed the same row first. MySQL's repeatable-read
                    // snapshot hides that row from this transaction, so only a new one can reuse it.
                    logger.LogInformation("Concurrent insert for word '{WordText}'; retrying the transaction once", normalizedWord);
                    await PersistAsync();
                }

                transactionStopwatch.Stop();
                metrics.TransactionMs = Math.Round(transactionStopwatch.Elapsed.TotalMilliseconds, 1);
            }
            catch (Exception ex)
            {
                transactionStopwatch.Stop();
                metrics.TransactionMs = Math.Round(transactionStopwatch.Elapsed.TotalMilliseconds, 1);
                logger.LogError(ex, "Database transaction block failed for word '{WordText}'", normalizedWord);
                throw;
            }

            if (explanation == null)
            {
                logger.LogError("Explanation unexpectedly null after DB transaction for word '{WordText}'", normalizedWord);
                throw new InvalidOperationException("Explanation is null after expected creation");
            }

            return explanation;
        }

        private sealed class ExplanationPipelineMetrics
        {
            public double LocalWordLookupMs { get; set; }
            public double LocalExplanationLookupMs { get; set; }
            public double LlmTotalMs { get; set; }
            public double CanonicalExtractMs { get; set; }
            public double TransactionMs { get; set; }
            public string ModelName { get; set; } = string.Empty;
            public bool LlmSuccess { get; set; }
            public bool UsedLocalExplanation { get; set; }
        }

    /// <summary>
    /// Extract the canonical word from the first line of AI markdown (e.g. "**apple**" -> "apple")
    /// </summary>
    internal string ExtractCanonicalWordFromMarkdown(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
            var annotationResult = SpeechAnnotationParser.Normalize(markdown);
            var cleanMarkdown = annotationResult.CleanMarkdown;
            if (string.IsNullOrWhiteSpace(cleanMarkdown)) return string.Empty;

            var firstLine = cleanMarkdown.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => !string.IsNullOrEmpty(l));
            if (!string.IsNullOrEmpty(firstLine))
            {
                // Prefer the first bold block **...** on the first non-empty line
                var start = firstLine.IndexOf("**", StringComparison.Ordinal);
                if (start >= 0)
                {
                    var end = firstLine.IndexOf("**", start + 2, StringComparison.Ordinal);
                    if (end > start + 1)
                    {
                        var candidate = firstLine.Substring(start + 2, end - (start + 2)).Trim();
                        if (!string.IsNullOrEmpty(candidate)) return candidate;
                    }
                }

                // Fallback: strip basic markdown characters and take the first token
                var cleaned = firstLine.Replace("**", "").Replace("*", "").Replace("`", "").Replace("#", "").Trim();
                var tokens = cleaned.Split(new[] { ' ', '\t', '-', '—', '\u2014', ',', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0) return tokens[0].Trim();
            }

            // As a last resort, return trimmed whole markdown
            return cleanMarkdown.Trim();
        }

        public async Task DelUserWordAsync(int userId, long wordExplanationId)
        {
            var userWord = await userWordRepository.GetFirstOrDefaultAsync(uw =>
                uw.UserId == userId && uw.WordExplanationId == wordExplanationId);

            if (userWord != null)
            {
                // The explanation is shared knowledge: removing a word only removes the user's link to it.
                await userWordRepository.DeleteAsync(userWord);
            }
            else
            {
                logger.LogWarning($"UserWord not found for deletion - UserId: {userId}, WordExplanationId: {wordExplanationId}");
            }
        }

        public async Task<WordExplanation> RefreshUserWordExplanationAsync(int userId, long wordExplanationId)
        {
            // 1. Get current explanation
            var currentExplanation = await wordExplanationRepository.GetFirstOrDefaultAsync(we => we.Id == wordExplanationId);
            if (currentExplanation == null)
            {
                logger.LogWarning($"Word explanation not found for refresh - WordExplanationId: {wordExplanationId}");
                throw new BusinessException("Word explanation not found");
            }

            // 1b. Verify the caller actually owns this word before doing any LLM work.
            var userWord = await userWordRepository.GetFirstOrDefaultAsync(uw =>
                uw.UserId == userId &&
                uw.WordCollectionId == currentExplanation.WordCollectionId);
            if (userWord == null)
            {
                logger.LogWarning($"User word not found for refresh - UserId: {userId}, WordCollectionId: {currentExplanation.WordCollectionId}");
                throw new BusinessException("User word not found");
            }

            // 2. Get all existing explanations for this word
            var existingExplanations = await wordExplanationRepository.GetListAsync(we =>
                we.WordCollectionId == currentExplanation.WordCollectionId &&
                we.LearningLanguage == currentExplanation.LearningLanguage &&
                we.ExplanationLanguage == currentExplanation.ExplanationLanguage);

            // 3. Extract used model names
            var usedModels = existingExplanations
                .Select(e => e.ProviderModelName)
                .Where(m => !string.IsNullOrEmpty(m))
                .ToHashSet();

            logger.LogInformation($"Found {usedModels.Count} existing models for word '{currentExplanation.WordText}': {string.Join(", ", usedModels)}");

            // 4. Find all suitable unused agents
            var availableAgents = configurationService.Agents;

            // Filter to get only agents that haven't been used yet
            var unusedAgents = availableAgents
                .Where(agent => !usedModels.Contains($"{agent.Provider}:{agent.ModelName}"))
                .ToList();

            if (!unusedAgents.Any())
            {
                logger.LogWarning($"All available models have been used for word '{currentExplanation.WordText}'");
                throw new BusinessException(
                    "Every available model has already explained this word.",
                    VocabularyConstants.ExplanationModelsExhaustedErrorCode);
            }

            // 5. Get language names for AI prompt
            var learningLangName = configurationService.GetLanguageName(currentExplanation.LearningLanguage);
            var explanationLangName = configurationService.GetLanguageName(currentExplanation.ExplanationLanguage);

            if (learningLangName == null || explanationLangName == null)
            {
                logger.LogError($"Language names not found - LearningLanguage: {currentExplanation.LearningLanguage}, ExplanationLanguage: {currentExplanation.ExplanationLanguage}");
                throw new InvalidOperationException("Language names not found");
            }

            // 6. Try to generate explanation with unused agents one by one
            WordExplanation? newExplanation = null;

            foreach (var agent in unusedAgents)
            {
                try
                {
                    logger.LogInformation($"Attempting refresh with agent: {agent.Provider}:{agent.ModelName}");

                    var generatedResult = await languageService.GetMarkdownExplanationResultAsync(
                        agent,
                        currentExplanation.WordText,
                        learningLangName,
                        explanationLangName);

                    if (!generatedResult.IsSuccess)
                    {
                        throw new InvalidOperationException(generatedResult.ErrorMessage);
                    }

                    newExplanation = BuildExplanation(
                        currentExplanation.WordCollectionId,
                        currentExplanation.WordText,
                        currentExplanation.LearningLanguage,
                        currentExplanation.ExplanationLanguage,
                        generatedResult,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    if (newExplanation != null)
                    {
                        break; // Success!
                    }

                    throw new InvalidOperationException("Generated explanation did not contain recoverable Markdown.");
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to refresh explanation with {Provider}:{Model}. Will try next available agent.",
                        agent.Provider, agent.ModelName);
                    // Continue to next agent
                }
            }

            if (newExplanation == null)
            {
                logger.LogError($"Failed to refresh explanation for '{currentExplanation.WordText}' with any of the {unusedAgents.Count} unused agents.");
                throw new BusinessException("Could not write a new explanation right now. Please try again.");
            }

            // 7. Store the new explanation
            var newExplanationId = await wordExplanationRepository.InsertReturnIdentityAsync(newExplanation);
            newExplanation.Id = newExplanationId;

            logger.LogInformation($"Successfully created new explanation - ID: {newExplanationId}, Word: '{newExplanation.WordText}', Provider: {newExplanation.ProviderModelName}");

            MaterializeSpeechRanges(newExplanation);
            return newExplanation;
        }

        public async Task<IList<WordExplanation>> MemoriesAsync(int userId, string localTimezone)
        {
            TimeZoneInfo timeZone = _GetTimeZone(localTimezone);
            var earliest = await userWordRepository.GetFirstOrDefaultAsync(uw => uw.UserId == userId, "CreatedAt");
            if (earliest == null) return new List<WordExplanation>();

            var memories = new List<WordExplanation>();
            var dayWindows = _GetTimestamps(earliest.CreatedAt, timeZone, DateTimeOffset.UtcNow);

            foreach (var window in dayWindows)
            {
                var wordExplanation = await db.Queryable<WordExplanation>()
                    .RightJoin<UserWord>((we, uw) => we.Id == uw.WordExplanationId)
                    .Where((we, uw) => uw.UserId == userId && uw.CreatedAt >= window.Start && uw.CreatedAt < window.NextStart)
                    .OrderBy((we, uw) => uw.CreatedAt)
                    .Select((we, uw) => new WordExplanation()
                    {
                        CreatedAt = uw.CreatedAt,
                        ReviewLevel = uw.ReviewLevel,
                        SeenCount = uw.SeenCount,
                        NextDueDate = uw.NextDueDate,
                        LastGradedDate = uw.LastGradedDate,
                    }, true)
                    .FirstAsync();

                if (wordExplanation != null)
                {
                    MaterializeSpeechRanges(wordExplanation);
                    memories.Add(wordExplanation);
                }
            }

            return memories;
        }

        public async Task<IList<WordExplanation>> MemoriesOnAsync(int userId, string localTimezone, string yyyyMMdd)
        {
            TimeZoneInfo timeZone = _GetTimeZone(localTimezone);
            if (string.IsNullOrWhiteSpace(yyyyMMdd) ||
                !DateTime.TryParseExact(
                    yyyyMMdd,
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date))
            {
                throw new BusinessException(
                    $"Invalid date format '{yyyyMMdd}'. Expected format: yyyyMMdd (e.g. 20250212).");
            }

            var dayWindow = _GetDayWindow(DateOnly.FromDateTime(date), timeZone);

            var words = await db.Queryable<WordExplanation>()
                .RightJoin<UserWord>((we, uw) => we.Id == uw.WordExplanationId)
                .Where((we, uw) => uw.UserId == userId && uw.CreatedAt >= dayWindow.Start && uw.CreatedAt < dayWindow.NextStart)
                .OrderBy((we, uw) => uw.CreatedAt)
                .Select((we, uw) => new WordExplanation()
                {
                    CreatedAt = uw.CreatedAt,
                    ReviewLevel = uw.ReviewLevel,
                    SeenCount = uw.SeenCount,
                    NextDueDate = uw.NextDueDate,
                    LastGradedDate = uw.LastGradedDate,
                }, true)
                .ToListAsync();

            foreach (var word in words)
            {
                MaterializeSpeechRanges(word);
            }

            return words;
        }

        /// <summary>
        /// Throws the distinct paywall <see cref="BusinessException"/> when a non-premium user at
        /// the configured free-word cap tries to add a genuinely new saved word (issue #37).
        /// <paramref name="targetExplanationId"/> is the explanation this add would link a UserWord
        /// to (null when none exists yet for this language pair). The add is exempt when the user
        /// already owns a UserWord for that explanation — a re-add or a cached re-add.
        /// </summary>
        private async Task EnforceFreeWordCapAsync(int userId, long? targetExplanationId)
        {
            var alreadyOwned = targetExplanationId != null
                && await userWordRepository.GetFirstOrDefaultAsync(uw =>
                       uw.UserId == userId && uw.WordExplanationId == targetExplanationId.Value) != null;
            if (alreadyOwned)
            {
                return;
            }

            if (await entitlementService.IsPremiumAsync(userId))
            {
                return;
            }

            var cap = entitlementService.FreeWordCap;
            var savedWordCount = await userWordRepository.GetUserWordsCountAsync(userId, null);
            if (savedWordCount >= cap)
            {
                logger.LogInformation(
                    "Free-word cap reached for user {UserId}: {SavedWordCount}/{Cap}; blocking new word before LLM",
                    userId, savedWordCount, cap);
                throw new BusinessException(
                    $"You've reached the free plan limit of {cap} saved words. Upgrade to premium to add more.",
                    EntitlementConstants.FreeWordCapReachedErrorCode);
            }
        }

        private async Task<UserWord> _HandleUserWord(int userId, WordExplanation explanationToReturn, TimeZoneInfo timeZone)
        {
            var userWord = await userWordRepository.GetFirstOrDefaultAsync(uw =>
                uw.UserId == userId && uw.WordExplanationId == explanationToReturn.Id);

            var currentTime = DateTime.UtcNow.ToUnixTimeSeconds();
            if (userWord == null)
            {
                var newUserWord = new UserWord
                {
                    UserId = userId,
                    WordCollectionId = explanationToReturn.WordCollectionId,
                    WordExplanationId = explanationToReturn.Id,
                    Status = 0,
                    CreatedAt = currentTime,
                    UpdatedAt = currentTime,
                    NextDueDate = ReviewSchedule.ToDateNumber(ReviewSchedule.Today(timeProvider, timeZone).AddDays(1))
                };
                await userWordRepository.InsertAsync(newUserWord);
                return newUserWord;
            }

            // Word exists - update UpdatedAt to move it to front of timeline
            userWord.UpdatedAt = currentTime;
            await userWordRepository.TouchAsync(userWord.Id, currentTime);

            return userWord;
        }


        private async Task<WordExplanation> _HandleExplanation(int userId, string wordText, string learningLanguageCode, string explanationLanguageCode,
            long wordCollectionId, ExplanationResult aiResult)
        {
            var explanation = await FindBestExplanationAsync(userId, wordCollectionId, learningLanguageCode, explanationLanguageCode);

            if (explanation is not null)
            {
                MaterializeSpeechRanges(explanation);
                return explanation;
            }

            logger.LogInformation("Reusing AI result for word '{WordText}' from provider {Provider}",
                wordText, aiResult.ModelName);

            var newExplanation = BuildExplanation(
                    wordCollectionId,
                    wordText,
                    learningLanguageCode,
                    explanationLanguageCode,
                    aiResult,
                    DateTime.UtcNow.ToUnixTimeSeconds())
                ?? throw new BusinessException("Could not generate a usable explanation for this word right now. Please try again.");
            var newExplanationId = await wordExplanationRepository.InsertReturnIdentityAsync(newExplanation);
            newExplanation.Id = newExplanationId;
            return newExplanation;
        }

        /// <summary>
        /// Turns a successful AI result into a row ready to insert, or null when it holds no usable Markdown.
        /// </summary>
        internal static WordExplanation? BuildExplanation(
            long wordCollectionId,
            string wordText,
            string learningLanguageCode,
            string explanationLanguageCode,
            ExplanationResult result,
            long createdAt)
        {
            var source = !string.IsNullOrEmpty(result.AnnotatedMarkdown)
                ? result.AnnotatedMarkdown
                : result.Markdown ?? string.Empty;
            var annotationResult = SpeechAnnotationParser.Normalize(source);
            if (!annotationResult.IsRecoverable || string.IsNullOrWhiteSpace(annotationResult.CleanMarkdown))
            {
                return null;
            }

            return new WordExplanation
            {
                WordCollectionId = wordCollectionId,
                WordText = wordText,
                LearningLanguage = learningLanguageCode,
                ExplanationLanguage = explanationLanguageCode,
                MarkdownExplanation = annotationResult.CleanMarkdown,
                AnnotatedMarkdownExplanation = annotationResult.PersistedSource,
                SpeechRanges = annotationResult.SpeechRanges.ToList(),
                ProviderModelName = result.ModelName,
                CreatedAt = createdAt,
            };
        }

        internal static void MaterializeSpeechRanges(WordExplanation explanation)
        {
            if (explanation.AnnotatedMarkdownExplanation == null)
            {
                var legacyMarkdown = SpeechAnnotationParser.Normalize(explanation.MarkdownExplanation);
                if (legacyMarkdown.IsRecoverable &&
                    !string.Equals(legacyMarkdown.CleanMarkdown, explanation.MarkdownExplanation, StringComparison.Ordinal))
                {
                    explanation.MarkdownExplanation = legacyMarkdown.CleanMarkdown;
                }

                explanation.SpeechRanges = null;
                return;
            }

            var annotationResult = SpeechAnnotationParser.Normalize(explanation.AnnotatedMarkdownExplanation);
            if (!annotationResult.IsRecoverable)
            {
                explanation.SpeechRanges = new List<SpeechRange>();
                return;
            }

            explanation.MarkdownExplanation = annotationResult.CleanMarkdown;
            explanation.SpeechRanges = annotationResult.SpeechRanges.ToList();
        }

        /// <summary>
        /// Finds or creates the shared row for the headword. The row of the text the user typed is
        /// never touched: rows carry no language, so it can be a valid word in another language.
        /// </summary>
        internal async Task<long> EnsureCanonicalWordAsync(string canonicalWord)
        {
            canonicalWord = NormalizeWord(canonicalWord);
            var existing = await wordCollectionRepository.GetFirstOrDefaultAsync(wc => wc.WordText == canonicalWord && wc.DeletedAt == null);
            return existing?.Id ?? await _AddWordCollection(canonicalWord, DateTime.UtcNow.ToUnixTimeSeconds());
        }

        /// <summary>
        /// Remembers that the model resolved a looked-up form to another word for this language pair.
        /// </summary>
        private async Task RememberLookupFormAsync(
            string form,
            string learningLanguageCode,
            string explanationLanguageCode,
            long wordCollectionId)
        {
            var currentTime = DateTime.UtcNow.ToUnixTimeSeconds();
            var mapping = await FindLookupFormAsync(form, learningLanguageCode, explanationLanguageCode);
            if (mapping == null)
            {
                await wordLookupFormRepository.InsertAsync(new WordLookupForm
                {
                    Form = form,
                    LearningLanguage = learningLanguageCode,
                    ExplanationLanguage = explanationLanguageCode,
                    WordCollectionId = wordCollectionId,
                    CreatedAt = currentTime,
                    UpdatedAt = currentTime
                });
            }
            else if (mapping.WordCollectionId != wordCollectionId)
            {
                mapping.WordCollectionId = wordCollectionId;
                mapping.UpdatedAt = currentTime;
                await wordLookupFormRepository.UpdateAsync(mapping);
            }
        }

        private Task<WordLookupForm?> FindLookupFormAsync(string form, string learningLanguageCode, string explanationLanguageCode) =>
            wordLookupFormRepository.GetFirstOrDefaultAsync(lookupForm =>
                lookupForm.Form == form &&
                lookupForm.LearningLanguage == learningLanguageCode &&
                lookupForm.ExplanationLanguage == explanationLanguageCode);

        /// <summary>
        /// Normalize word text for consistent comparisons and storage by trimming surrounding
        /// whitespace and punctuation and lowercasing while preserving internal punctuation.
        /// </summary>
        internal static string NormalizeWord(string word)
        {
            if (string.IsNullOrWhiteSpace(word)) return string.Empty;

            var trimmed = word.Trim();
            var start = 0;
            var end = trimmed.Length - 1;

            while (start <= end && (char.IsWhiteSpace(trimmed[start]) || char.IsPunctuation(trimmed[start])))
            {
                start++;
            }

            while (end >= start && (char.IsWhiteSpace(trimmed[end]) || char.IsPunctuation(trimmed[end])))
            {
                end--;
            }

            return start > end
                ? string.Empty
                : trimmed.Substring(start, end - start + 1).ToLowerInvariant();
        }

        /// <summary>
        /// Call AI with limited retries and return ExplanationResult. This wraps the ILanguageService call.
        /// </summary>
        private async Task<ExplanationResult> InvokeAiServiceAsync(string inputText, string nativeLanguageName, string targetLanguageName)
        {
            var stopwatch = Stopwatch.StartNew();
            logger.LogInformation("Starting AI call (invoke+fallback) for word '{InputText}', native: {NativeLanguage}, target: {TargetLanguage}",
                inputText, nativeLanguageName, targetLanguageName);

            try
            {
                var result = await languageService.GetMarkdownExplanationWithFallbackAsync(inputText, nativeLanguageName, targetLanguageName);
                stopwatch.Stop();

                if (result.IsSuccess)
                {
                    logger.LogInformation("AI call succeeded in {ElapsedMs}ms for word '{InputText}', provider: {ProviderModel}",
                        stopwatch.ElapsedMilliseconds, inputText, result.ModelName);
                }
                else
                {
                    logger.LogWarning("AI call failed in {ElapsedMs}ms for word '{InputText}', error: {ErrorMessage}",
                        stopwatch.ElapsedMilliseconds, inputText, result.ErrorMessage);
                }

                return result;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                logger.LogWarning(ex, "AI call threw exception after {ElapsedMs}ms for word '{InputText}'",
                    stopwatch.ElapsedMilliseconds, inputText);
                return new ExplanationResult { IsSuccess = false, Markdown = string.Empty, ErrorMessage = ex.Message };
            }
        }

        private async Task<long> _AddWordCollection(string wordText, long currentTime)
        {
            // Ensure the word text is normalized before insert
            var normalized = NormalizeWord(wordText);
            var newCollectionWord = new WordCollection
            {
                WordText = normalized,
                QueryCount = 1,
                CreatedAt = currentTime,
                UpdatedAt = currentTime
            };

            try
            {
                return await wordCollectionRepository.InsertReturnIdentityAsync(newCollectionWord);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Insert WordCollection failed for '{WordText}'; attempting to re-query existing record", normalized);
                // The unique index on WordText also covers soft-deleted rows, so the conflict is either
                // a concurrent insert or a deleted row to bring back.
                var existing = await wordCollectionRepository.GetFirstOrDefaultAsync(wc => wc.WordText == normalized);
                if (existing != null)
                {
                    if (existing.DeletedAt != null)
                    {
                        existing.DeletedAt = null;
                        existing.UpdatedAt = currentTime;
                        await wordCollectionRepository.UpdateAsync(existing);
                    }

                    return existing.Id;
                }
                // If not found, rethrow original exception for visibility
                throw;
            }
        }

        internal static TimeZoneInfo _GetTimeZone(string? localTimezone)
        {
            if (string.IsNullOrWhiteSpace(localTimezone))
            {
                throw new BusinessException("localTimezone is required.");
            }

            var timeZoneId = localTimezone.Trim();
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException)
            {
                throw new BusinessException($"Unknown local timezone '{localTimezone}'.");
            }
            catch (InvalidTimeZoneException)
            {
                throw new BusinessException($"Invalid local timezone '{localTimezone}'.");
            }
            catch (ArgumentException)
            {
                throw new BusinessException($"Invalid local timezone '{localTimezone}'.");
            }
        }

        internal static (long Start, long NextStart)[] _GetTimestamps(
            long initialUnixTimestamp,
            TimeZoneInfo targetTimeZone,
            DateTimeOffset now)
        {
            DateOnly startDate = DateOnly.FromDateTime(initialUnixTimestamp.ToDateTimeOffset(targetTimeZone).Date);
            DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, targetTimeZone).Date);

            var dayWindows = new List<(long Start, long NextStart)>();

            // Add spaced repetition intervals optimized for vocabulary learning
            var dayIntervals = new[] { 0, 1, 3, 7, 14, 30, 60, 90, 180, 365 }; // today, yesterday, 3 days, 1 week, 2 weeks, 1 month, 2 months, 3 months, 6 months, 1 year

            foreach (var daysAgo in dayIntervals)
            {
                DateOnly targetDate = today.AddDays(-daysAgo);

                // Compare local calendar dates so the current time of day cannot drop
                // the first memory bucket when the user started later on that date.
                if (targetDate >= startDate)
                {
                    dayWindows.Add(_GetDayWindow(targetDate, targetTimeZone));
                }
            }

            return dayWindows.OrderBy(window => window.Start).ToArray();
        }

        /// <summary>
        /// Creates the half-open Unix-second window for one local calendar date.
        /// </summary>
        internal static (long Start, long NextStart) _GetDayWindow(DateOnly date, TimeZoneInfo timeZone)
        {
            DateOnly nextDate;
            try
            {
                nextDate = date.AddDays(1);
            }
            catch (ArgumentOutOfRangeException)
            {
                throw new BusinessException($"Date '{date:yyyyMMdd}' has no next calendar day.");
            }

            return (
                _GetLocalDateStartTimestamp(date, timeZone),
                _GetLocalDateStartTimestamp(nextDate, timeZone));
        }

        private static long _GetLocalDateStartTimestamp(DateOnly date, TimeZoneInfo timeZone)
        {
            var localDateTime = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

            // Some zones move clocks forward at midnight. Move to the first valid
            // local instant instead of losing the calendar day altogether.
            while (timeZone.IsInvalidTime(localDateTime))
            {
                localDateTime = localDateTime.AddSeconds(1);
            }

            TimeSpan offset;
            if (timeZone.IsAmbiguousTime(localDateTime))
            {
                // The larger offset maps this local instant to the earlier UTC instant.
                offset = timeZone.GetAmbiguousTimeOffsets(localDateTime).Max();
            }
            else
            {
                offset = timeZone.GetUtcOffset(localDateTime);
            }

            return new DateTimeOffset(localDateTime, offset).ToUnixTimeSeconds();
        }

        public async Task<Models.DTOs.Vocabulary.ExplanationsResponse> GetAllExplanationsForWordAsync(
            int userId,
            long wordCollectionId,
            string learningLanguage,
            string explanationLanguage)
        {
            // Get all explanations for this word
            var explanations = await wordExplanationRepository.GetListAsync(we =>
                we.WordCollectionId == wordCollectionId &&
                we.LearningLanguage == learningLanguage &&
                we.ExplanationLanguage == explanationLanguage);

            // Order by creation time (newest first)
            var orderedExplanations = explanations
                .OrderByDescending(e => e.CreatedAt)
                .ToList();

            foreach (var explanation in orderedExplanations)
            {
                MaterializeSpeechRanges(explanation);
            }

            logger.LogInformation($"Found {orderedExplanations.Count} explanations for word collection {wordCollectionId}");

            // Get the user's default explanation from this language pair only.
            var userWord = await GetUserWordForExplanationIdsAsync(
                userId,
                wordCollectionId,
                orderedExplanations.Select(e => e.Id));

            return new Models.DTOs.Vocabulary.ExplanationsResponse
            {
                Explanations = orderedExplanations,
                UserDefaultExplanationId = userWord?.WordExplanationId
            };
        }

        public async Task SwitchUserDefaultExplanationAsync(
            int userId,
            long wordCollectionId,
            long newExplanationId)
        {
            // Validate: explanation exists and matches word collection
            var explanation = await wordExplanationRepository.GetFirstOrDefaultAsync(we => we.Id == newExplanationId);
            if (explanation == null)
            {
                logger.LogWarning($"Explanation not found - ExplanationId: {newExplanationId}");
                throw new BusinessException("Explanation not found");
            }

            if (explanation.WordCollectionId != wordCollectionId)
            {
                logger.LogWarning($"Explanation {newExplanationId} does not belong to word collection {wordCollectionId}");
                throw new InvalidOperationException("Explanation does not belong to this word");
            }

            var pairExplanationIds = (await wordExplanationRepository.GetListAsync(we =>
                    we.WordCollectionId == wordCollectionId &&
                    we.LearningLanguage == explanation.LearningLanguage &&
                    we.ExplanationLanguage == explanation.ExplanationLanguage))
                .Select(we => we.Id);

            // Update the user's default from the new explanation's language pair only.
            var userWord = await GetUserWordForExplanationIdsAsync(
                userId,
                wordCollectionId,
                pairExplanationIds);

            if (userWord == null)
            {
                logger.LogWarning($"User word not found - UserId: {userId}, WordCollectionId: {wordCollectionId}");
                throw new BusinessException("User word not found");
            }

            await userWordRepository.SwitchExplanationAsync(
                userWord.Id, newExplanationId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            logger.LogInformation($"Switched default explanation for user {userId}, word collection {wordCollectionId} to explanation {newExplanationId}");
        }

        private async Task<UserWord?> GetUserWordForExplanationIdsAsync(
            int userId,
            long wordCollectionId,
            IEnumerable<long> explanationIds)
        {
            var candidateExplanationIds = explanationIds.ToArray();
            if (candidateExplanationIds.Length == 0)
            {
                return null;
            }

            return await userWordRepository.GetFirstOrDefaultAsync(uw =>
                uw.UserId == userId &&
                uw.WordCollectionId == wordCollectionId &&
                candidateExplanationIds.Contains(uw.WordExplanationId));
        }
    }
}
