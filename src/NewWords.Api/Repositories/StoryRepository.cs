using Api.Framework;
using NewWords.Api.Entities;
using SqlSugar;

namespace NewWords.Api.Repositories;

public class StoryRepository : RepositoryBase<Story>, IStoryRepository
{
    private readonly ISqlSugarClient _dbClient;

    public StoryRepository(ISqlSugarClient dbClient) : base(dbClient)
    {
        _dbClient = dbClient;
    }

    public async Task DecrementFavoriteCountsForUserAsync(int userId)
    {
        const string sql = """
            UPDATE Stories story
            INNER JOIN (
                SELECT favorite.StoryId, COUNT(*) AS RemovedCount
                FROM UserFavoriteStories favorite
                INNER JOIN Stories ownedStory ON ownedStory.Id = favorite.StoryId
                WHERE favorite.UserId = @userId
                  AND ownedStory.UserId <> @userId
                GROUP BY favorite.StoryId
            ) removed ON removed.StoryId = story.Id
            SET story.FavoriteCount = GREATEST(0, story.FavoriteCount - removed.RemovedCount)
            """;

        await _dbClient.Ado.ExecuteCommandAsync(sql, new SugarParameter("@userId", userId));
    }
}
