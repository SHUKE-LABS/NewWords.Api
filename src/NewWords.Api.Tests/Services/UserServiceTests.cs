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
                LanguageSetupCompleted = true,
                CreatedAt = 1_700_000_000,
            });
        var service = new UserService(repository.Object);

        var profile = await service.GetUserProfileAsync(7);

        profile.Should().NotBeNull();
        profile!.EmailVerified.Should().Be(1);
        profile.LanguageSetupCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateUserProfileAsync_MarksLanguageSetupCompletedWhenValuesDoNotChange()
    {
        var user = new User
        {
            Id = 7,
            NativeLanguage = "en-US",
            CurrentLearningLanguage = "zh-CN",
        };
        var repository = new Mock<IUserRepository>();
        repository.Setup(item => item.GetByIdAsync(7)).ReturnsAsync(user);
        repository.Setup(item => item.UpdateAsync(user)).ReturnsAsync(true);
        var service = new UserService(repository.Object);

        var result = await service.UpdateUserProfileAsync(
            7,
            new NewWords.Api.Models.DTOs.User.UpdateProfileRequestDto
            {
                NativeLanguage = "en-US",
                CurrentLearningLanguage = "zh-CN",
            });

        result.Should().BeTrue();
        user.LanguageSetupCompleted.Should().BeTrue();
        repository.Verify(item => item.UpdateAsync(user), Times.Once);
    }

    [Fact]
    public async Task UpdateUserProfileAsync_FailedUpdateLeavesLanguageSetupUnchanged()
    {
        var user = new User
        {
            Id = 7,
            NativeLanguage = "en-US",
            CurrentLearningLanguage = "zh-CN",
        };
        var repository = new Mock<IUserRepository>();
        repository.Setup(item => item.GetByIdAsync(7)).ReturnsAsync(user);
        repository.Setup(item => item.UpdateAsync(user)).ReturnsAsync(false);
        var service = new UserService(repository.Object);

        var result = await service.UpdateUserProfileAsync(
            7,
            new NewWords.Api.Models.DTOs.User.UpdateProfileRequestDto
            {
                NativeLanguage = "zh-CN",
                CurrentLearningLanguage = "en-US",
            });

        result.Should().BeFalse();
        user.NativeLanguage.Should().Be("en-US");
        user.CurrentLearningLanguage.Should().Be("zh-CN");
        user.LanguageSetupCompleted.Should().BeFalse();
        repository.Verify(item => item.UpdateAsync(user), Times.Once);
    }
}
