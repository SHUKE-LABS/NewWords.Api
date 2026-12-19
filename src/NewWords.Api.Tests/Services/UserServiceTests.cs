using FluentAssertions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class UserServiceTests
{
    [Fact]
    public async Task GetUserProfileAsync_MapsEmailVerified()
    {
        var repository = new Mock<IUserRepository>();
        repository
            .Setup(item => item.GetByIdAsync(7))
            .ReturnsAsync(new User
            {
                Id = 7,
                Email = "alice@example.test",
                EmailVerified = 1,
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
                CreatedAt = 1_700_000_000,
            });
        var service = new UserService(repository.Object);

        var profile = await service.GetUserProfileAsync(7);

        profile.Should().NotBeNull();
        profile!.EmailVerified.Should().Be(1);
    }
}
