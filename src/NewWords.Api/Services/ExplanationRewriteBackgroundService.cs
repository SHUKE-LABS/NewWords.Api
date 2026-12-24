using Api.Framework;
using LLM;
using LLM.Models;
using LLM.Services;
using NewWords.Api.Entities;
using NewWords.Api.Models;
using SqlSugar;

namespace NewWords.Api.Services
{
    /// <summary>
    /// Writes a new explanation, with the first explanation model only, for every word and language
    /// pair that has none since a cut-off. Progress lives in WordExplanations, so a restart continues
    /// where the last run stopped. Old rows and UserWords are never changed.
    /// </summary>
    public class ExplanationRewriteBackgroundService(
        ISqlSugarClient db,
        ILanguageService languageService,
        IConfigurationService configurationService,
        IRepositoryBase<WordExplanation> wordExplanationRepository,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<ExplanationRewriteBackgroundService> logger)
        : BackgroundService
    {
        private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan PauseDuration = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan ReportInterval = TimeSpan.FromHours(1);
        private const int MaxConsecutiveFailures = 5;

        // The unique index allows one row per pair and model, so a pair the current model has already
        // explained cannot get another one.
        private const string PendingPairsSql = """
            FROM WordExplanations we
            JOIN WordCollection wc ON wc.Id = we.WordCollectionId
            LEFT JOIN (SELECT DISTINCT WordExplanationId FROM UserWords) uw ON uw.WordExplanationId = we.Id
            GROUP BY we.WordCollectionId, we.LearningLanguage, we.ExplanationLanguage
            HAVING MAX(we.CreatedAt) < @cutoff
               AND MAX(CASE WHEN we.ProviderModelName = @model THEN 1 ELSE 0 END) = 0
            """;

        // Pairs that failed; they wait for the next restart.
        private readonly HashSet<(long WordCollectionId, string LearningLanguage, string ExplanationLanguage)> _skippedPairs = [];
        private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
        private DateTimeOffset _nextReportAt = DateTimeOffset.MinValue;
        private DateTime _failureDay;
        private int _failedToday;
        private int _consecutiveFailures;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var worked = false;
                try
                {
                    worked = await RunRoundAsync();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Explanation rewrite round failed");
                }

                if (!worked)
                {
                    await Task.Delay(IdleDelay, timeProvider, stoppingToken);
                }
            }
        }

        /// <summary>
        /// Rewrites at most one batch of MaxParallel pairs. Returns false when there was nothing to do.
        /// </summary>
        internal async Task<bool> RunRoundAsync()
        {
            var options = configuration.GetSection(ExplanationRewriteOptions.SectionName)
                .Get<ExplanationRewriteOptions>() ?? new ExplanationRewriteOptions();
            if (!options.Enabled)
            {
                return false;
            }

            var now = timeProvider.GetUtcNow();
            var reportDue = now >= _nextReportAt;
            if (reportDue)
            {
                _nextReportAt = now + ReportInterval;
            }

            var agent = LanguageService.SelectExplanationAgents(
                configurationService.Agents, configurationService.PreferredExplanationModels).FirstOrDefault();
            if (agent == null || options.CutoffUtc == null || options.MaxParallel <= 0 || options.MaxPerDay <= 0)
            {
                if (reportDue)
                {
                    logger.LogWarning(
                        "Explanation rewrite is enabled but idle: it needs an agent, CutoffUtc, and positive MaxParallel and MaxPerDay");
                }

                return false;
            }

            if (_failureDay != now.UtcDateTime.Date)
            {
                _failureDay = now.UtcDateTime.Date;
                _failedToday = 0;
            }

            var cutoff = options.CutoffUtc.Value.ToUnixTimeSeconds();
            var model = $"{agent.Provider}:{agent.ModelName}";
            var doneToday = await CountDoneSinceAsync(new DateTimeOffset(_failureDay, TimeSpan.Zero).ToUnixTimeSeconds());

            if (reportDue)
            {
                logger.LogInformation(
                    "Explanation rewrite: done today {DoneToday}, failed today {FailedToday}, remaining {Remaining}",
                    doneToday, _failedToday, await CountPendingAsync(cutoff, model));
            }

            var batchSize = Math.Min(options.MaxParallel, options.MaxPerDay - doneToday);
            if (now < _pausedUntil || batchSize <= 0)
            {
                return false;
            }

            var batch = await GetNextBatchAsync(cutoff, model, batchSize);
            if (batch.Count == 0)
            {
                return false;
            }

            var results = await Task.WhenAll(batch.Select(old => GenerateAsync(agent, old)));
            for (var i = 0; i < batch.Count; i++)
            {
                await HandleResultAsync(batch[i], results[i]);
            }

            return true;
        }

        private async Task<ExplanationResult> GenerateAsync(Agent agent, WordExplanation old)
        {
            var learningLanguage = configurationService.GetLanguageName(old.LearningLanguage);
            var explanationLanguage = configurationService.GetLanguageName(old.ExplanationLanguage);
            if (learningLanguage == null || explanationLanguage == null)
            {
                return new ExplanationResult { ErrorMessage = "Unsupported language" };
            }

            try
            {
                return await languageService.GetMarkdownExplanationResultAsync(
                    agent, old.WordText, learningLanguage, explanationLanguage);
            }
            catch (Exception ex)
            {
                return new ExplanationResult { ErrorMessage = ex.Message };
            }
        }

        private async Task HandleResultAsync(WordExplanation old, ExplanationResult result)
        {
            // Rate limit, exhausted quota or credit, or a rejected key: the word is not at fault.
            if (result.HttpStatusCode is 401 or 402 or 403 or 429)
            {
                Pause($"the provider answered HTTP {result.HttpStatusCode}");
                return;
            }

            var error = result.ErrorMessage;
            if (result.IsSuccess)
            {
                try
                {
                    var explanation = VocabularyService.BuildExplanation(
                        old.WordCollectionId,
                        old.WordText,
                        old.LearningLanguage,
                        old.ExplanationLanguage,
                        result,
                        timeProvider.GetUtcNow().ToUnixTimeSeconds());
                    if (explanation != null)
                    {
                        await wordExplanationRepository.InsertReturnIdentityAsync(explanation);
                        _consecutiveFailures = 0;
                        return;
                    }

                    error = "No usable Markdown";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }

            _skippedPairs.Add(PairOf(old));
            _failedToday++;
            logger.LogWarning(
                "Explanation rewrite failed for '{WordText}' ({LearningLanguage} to {ExplanationLanguage}); skipped until the next restart: {ErrorMessage}",
                old.WordText, old.LearningLanguage, old.ExplanationLanguage, error);

            // Repeated failures suggest an outage; without a pause it would skip the whole backlog.
            if (++_consecutiveFailures >= MaxConsecutiveFailures)
            {
                Pause($"{_consecutiveFailures} words failed in a row");
            }
        }

        private void Pause(string reason)
        {
            _consecutiveFailures = 0;
            _pausedUntil = timeProvider.GetUtcNow() + PauseDuration;
            logger.LogWarning("Explanation rewrite pauses until {PausedUntil:u}: {Reason}", _pausedUntil, reason);
        }

        /// <summary>
        /// Counts the explanations created since then for pairs that already had one. This includes
        /// words regenerated by users, which the table does not tell apart.
        /// </summary>
        private Task<int> CountDoneSinceAsync(long since) => db.Ado.GetIntAsync("""
            SELECT COUNT(*) FROM WordExplanations we
            WHERE we.CreatedAt >= @since AND EXISTS (
                SELECT 1 FROM WordExplanations older
                WHERE older.WordCollectionId = we.WordCollectionId
                  AND older.LearningLanguage = we.LearningLanguage
                  AND older.ExplanationLanguage = we.ExplanationLanguage
                  AND older.Id < we.Id)
            """, new SugarParameter("@since", since));

        private Task<int> CountPendingAsync(long cutoff, string model) => db.Ado.GetIntAsync(
            $"SELECT COUNT(*) FROM (SELECT MAX(we.Id) AS Id {PendingPairsSql}) pending",
            new SugarParameter("@cutoff", cutoff),
            new SugarParameter("@model", model));

        /// <summary>
        /// Returns the newest explanation of each of the next pairs: words in a user's list first,
        /// then the most queried.
        /// </summary>
        private async Task<List<WordExplanation>> GetNextBatchAsync(long cutoff, string model, int size)
        {
            var pairs = await db.Ado.SqlQueryAsync<WordExplanation>(
                $"""
                SELECT MAX(we.Id) AS Id, we.WordCollectionId, we.LearningLanguage, we.ExplanationLanguage
                {PendingPairsSql}
                ORDER BY MAX(CASE WHEN uw.WordExplanationId IS NULL THEN 0 ELSE 1 END) DESC,
                         MAX(wc.QueryCount) DESC,
                         MAX(we.Id)
                LIMIT @limit
                """,
                new SugarParameter("@cutoff", cutoff),
                new SugarParameter("@model", model),
                new SugarParameter("@limit", size + _skippedPairs.Count));
            var nextIds = pairs.Where(pair => !_skippedPairs.Contains(PairOf(pair))).Take(size).Select(pair => pair.Id).ToList();
            if (nextIds.Count == 0)
            {
                return [];
            }

            // The database returns these rows in any order; restore the priority order.
            var rows = await db.Queryable<WordExplanation>().Where(we => nextIds.Contains(we.Id)).ToListAsync();
            return rows.OrderBy(row => nextIds.IndexOf(row.Id)).ToList();
        }

        private static (long, string, string) PairOf(WordExplanation explanation) =>
            (explanation.WordCollectionId, explanation.LearningLanguage, explanation.ExplanationLanguage);
    }
}
