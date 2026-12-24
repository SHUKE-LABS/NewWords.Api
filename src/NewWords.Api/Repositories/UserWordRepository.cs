using Api.Framework;
using NewWords.Api.Entities;
using NewWords.Api.Enums;
using SqlSugar;

namespace NewWords.Api.Repositories
{
    public class UserWordRepository(ISqlSugarClient dbClient) : RepositoryBase<UserWord>(dbClient), IUserWordRepository
    {
        public async Task<UserWord?> GetByUserAndWordIdAsync(long userId, int wordId)
        {
            return await GetFirstOrDefaultAsync(uw => uw.UserId == userId && uw.WordExplanationId == wordId);
        }

        public async Task<List<UserWord>> GetUserWordsAsync(long userId, FamiliarityLevel? status, int page, int pageSize)
        {
            var query = db.Queryable<UserWord>()
                .Where(uw => uw.UserId == userId);

            if (status.HasValue)
            {
                query = query.Where(uw => uw.Status == status.Value);
            }

            page = System.Math.Max(1, page);
            pageSize = System.Math.Clamp(pageSize, 1, 100);

            return await query
                .OrderBy(uw => uw.CreatedAt, OrderByType.Desc)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> GetUserWordsCountAsync(long userId, FamiliarityLevel? status)
        {
            var query = db.Queryable<UserWord>()
                .Where(uw => uw.UserId == userId);

            if (status.HasValue)
            {
                query = query.Where(uw => uw.Status == status.Value);
            }

            return await query.CountAsync();
        }

        public async Task<int> CountGradedOnAsync(int userId, int today)
        {
            return await db.Queryable<UserWord>()
                .Where(uw => uw.UserId == userId && uw.LastGradedDate == today)
                .CountAsync();
        }

        public async Task<List<WordExplanation>> GetDueWordsAsync(int userId, int today, int take)
        {
            return await db.Queryable<WordExplanation>()
                .InnerJoin<UserWord>((we, uw) => we.Id == uw.WordExplanationId)
                .Where((we, uw) => uw.UserId == userId && uw.NextDueDate <= today)
                .OrderBy((we, uw) => uw.NextDueDate)
                .OrderBy((we, uw) => uw.Id)
                .Select((we, uw) => new WordExplanation()
                {
                    CreatedAt = uw.CreatedAt,
                    UpdatedAt = uw.UpdatedAt,
                    ReviewLevel = uw.ReviewLevel,
                    SeenCount = uw.SeenCount,
                    NextDueDate = uw.NextDueDate,
                    LastGradedDate = uw.LastGradedDate,
                }, true)
                .Take(take)
                .ToListAsync();
        }

        public async Task<int> TryApplyGradeAsync(
            int userId, long wordExplanationId, int expectedLevel, int newLevel, int nextDueDate, int today)
        {
            return await db.Updateable<UserWord>()
                .SetColumns(uw => new UserWord
                {
                    ReviewLevel = newLevel,
                    SeenCount = uw.SeenCount + 1,
                    NextDueDate = nextDueDate,
                    LastGradedDate = today,
                })
                .Where(uw => uw.UserId == userId
                    && uw.WordExplanationId == wordExplanationId
                    && uw.ReviewLevel == expectedLevel
                    && (uw.LastGradedDate == null || uw.LastGradedDate != today))
                .ExecuteCommandAsync();
        }

        public async Task TouchAsync(long id, long updatedAt)
        {
            await db.Updateable<UserWord>()
                .SetColumns(uw => new UserWord { UpdatedAt = updatedAt })
                .Where(uw => uw.Id == id)
                .ExecuteCommandAsync();
        }

        public async Task SwitchExplanationAsync(long id, long wordExplanationId, long updatedAt)
        {
            await db.Updateable<UserWord>()
                .SetColumns(uw => new UserWord { WordExplanationId = wordExplanationId, UpdatedAt = updatedAt })
                .Where(uw => uw.Id == id)
                .ExecuteCommandAsync();
        }
    }
}
