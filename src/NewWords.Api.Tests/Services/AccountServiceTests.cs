using FluentAssertions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AccountServiceTests
{
    [Fact]
    public async Task UpdateUserLanguagesAsync_MarksLanguageSetupCompletedWhenValuesDoNotChange()
    {
        var user = new User
        {
            Id = 7,
            NativeLanguage = "en",
            CurrentLearningLanguage = "en",
        };
        var repository = new Mock<IUserRepository>();
        repository.Setup(item => item.GetByIdAsync(7)).ReturnsAsync(user);
        repository.Setup(item => item.UpdateAsync(user)).ReturnsAsync(true);
        var service = new AccountService(repository.Object);

        var result = await service.UpdateUserLanguagesAsync(
            7,
            new UpdateLanguagesRequestDto
            {
                NativeLanguage = "en",
                LearningLanguage = "en",
            });

        result.Should().BeTrue();
        user.LanguageSetupCompleted.Should().BeTrue();
        repository.Verify(item => item.UpdateAsync(user), Times.Once);
    }

    [Fact]
    public async Task UpdateUserLanguagesAsync_FailedUpdateReturnsFalseWithoutSecondWrite()
    {
        var user = new User
        {
            Id = 7,
            NativeLanguage = "zh-CN",
            CurrentLearningLanguage = "en",
        };
        var repository = new Mock<IUserRepository>();
        repository.Setup(item => item.GetByIdAsync(7)).ReturnsAsync(user);
        repository.Setup(item => item.UpdateAsync(user)).ReturnsAsync(false);
        var service = new AccountService(repository.Object);

        var result = await service.UpdateUserLanguagesAsync(
            7,
            new UpdateLanguagesRequestDto
            {
                NativeLanguage = "zh-CN",
                LearningLanguage = "en",
            });

        result.Should().BeFalse();
        user.NativeLanguage.Should().Be("zh-CN");
        user.CurrentLearningLanguage.Should().Be("en");
        user.LanguageSetupCompleted.Should().BeFalse();
        repository.Verify(item => item.UpdateAsync(user), Times.Once);
    }

    [Fact]
    public void LanguageSetupCompleted_IsNotClientSettable()
    {
        typeof(UpdateLanguagesRequestDto).GetProperty(nameof(User.LanguageSetupCompleted))
            .Should().BeNull();
        typeof(UpdateProfileRequestDto).GetProperty(nameof(User.LanguageSetupCompleted))
            .Should().BeNull();
    }
}
