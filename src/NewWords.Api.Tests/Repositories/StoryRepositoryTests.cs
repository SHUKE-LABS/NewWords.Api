using FluentAssertions;
using Moq;
using NewWords.Api.Repositories;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Repositories;

public class StoryRepositoryTests
{
    [Fact]
    public async Task DecrementFavoriteCountsForUser_UsesGroupedNonOwnedFavoritesAndFloor()
    {
        var db = new Mock<ISqlSugarClient>();
        var ado = new Mock<IAdo>();
        string? executedSql = null;

        ado.Setup(command => command.ExecuteCommandAsync(
                It.IsAny<string>(), It.IsAny<SugarParameter[]>()))
            .Callback<string, SugarParameter[]>((sql, _) => executedSql = sql)
            .ReturnsAsync(1);
        db.SetupGet(client => client.Ado).Returns(ado.Object);

        await new StoryRepository(db.Object).DecrementFavoriteCountsForUserAsync(42);

        executedSql.Should().Contain("GROUP BY favorite.StoryId");
        executedSql.Should().Contain("ownedStory.UserId <> @userId");
        executedSql.Should().Contain("GREATEST(0, story.FavoriteCount - removed.RemovedCount)");
    }
}
