using System.Linq.Expressions;
using System.Text.Json;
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
                PasswordHash = "$2b$11$test-hash",
                CreatedAt = 1_700_000_000,
            });
        var service = new UserService(repository.Object);

        var profile = await service.GetUserProfileAsync(7);

        profile.Should().NotBeNull();
        profile!.EmailVerified.Should().Be(1);
        profile.LanguageSetupCompleted.Should().BeTrue();
        profile.HasPassword.Should().BeTrue();
        var serializedProfile = JsonSerializer.Serialize(profile);
        serializedProfile.Should().Contain("\"hasPassword\":true");
        serializedProfile.Should().NotContain("passwordHash");
        serializedProfile.Should().NotContain("$2b$11$test-hash");
    }

    [Fact]
    public async Task GetUserProfileAsync_ReportsNoPasswordForPasswordlessUser()
    {
        var repository = new Mock<IUserRepository>();
        repository
            .Setup(item => item.GetByIdAsync(7))
            .ReturnsAsync(new User { Id = 7, PasswordHash = string.Empty });
        var service = new UserService(repository.Object);

        var profile = await service.GetUserProfileAsync(7);

        profile.Should().NotBeNull();
        profile!.HasPassword.Should().BeFalse();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task UpdateUserProfileAsync_CompletesLanguageSetupAndReportsWhetherTheUserWasFound(
        int updatedRows, bool expected)
    {
        var written = new User();
        var repository = new Mock<IUserRepository>();
        repository
            .Setup(item => item.UpdateAsync(
                It.IsAny<Expression<Func<User, User>>>(), It.IsAny<Expression<Func<User, bool>>>()))
            .Callback((Expression<Func<User, User>> set, Expression<Func<User, bool>> where) =>
            {
                written = set.Compile()(new User());
                where.Compile()(new User { Id = 7 }).Should().BeTrue();
                where.Compile()(new User { Id = 8 }).Should().BeFalse();
            })
            .ReturnsAsync(updatedRows);
        var service = new UserService(repository.Object);

        var result = await service.UpdateUserProfileAsync(
            7,
            new NewWords.Api.Models.DTOs.User.UpdateProfileRequestDto
            {
                NativeLanguage = "zh-CN",
                CurrentLearningLanguage = "en",
            });

        result.Should().Be(expected);
        written.NativeLanguage.Should().Be("zh-CN");
        written.CurrentLearningLanguage.Should().Be("en");
        written.LanguageSetupCompleted.Should().BeTrue();
    }
}
