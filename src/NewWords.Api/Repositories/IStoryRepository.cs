using Api.Framework;
using NewWords.Api.Entities;

namespace NewWords.Api.Repositories;

public interface IStoryRepository : IRepositoryBase<Story>
{
    Task DecrementFavoriteCountsForUserAsync(int userId);
}
