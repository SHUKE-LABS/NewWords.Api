using System.Linq.Expressions;
using Api.Framework;
using FluentAssertions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AccountServiceTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task UpdateUserLanguagesAsync_CompletesLanguageSetupAndReportsWhetherTheUserWasFound(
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
        var service = new AccountService(
            repository.Object,
            Mock.Of<IRepositoryBase<UserExternalLogin>>(),
            Mock.Of<IGoogleIdTokenVerifier>(),
            Mock.Of<IAppleIdTokenVerifier>(),
            TimeProvider.System);

        var result = await service.UpdateUserLanguagesAsync(
            7,
            new UpdateLanguagesRequestDto
            {
                NativeLanguage = "zh-CN",
                LearningLanguage = "en",
            });

        result.Should().Be(expected);
        written.NativeLanguage.Should().Be("zh-CN");
        written.CurrentLearningLanguage.Should().Be("en");
        written.LanguageSetupCompleted.Should().BeTrue();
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
