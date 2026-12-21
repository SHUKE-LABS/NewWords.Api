using System.Linq.Expressions;
using Api.Framework;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppleExternalLoginTokenRevocationHookTests
{
    private readonly Mock<IRepositoryBase<UserExternalLogin>> repository = new();
    private readonly Mock<IAppleSignInClient> appleSignInClient = new();

    [Fact]
    public async Task RevokeAsync_RevokesAppleRefreshTokensAndSkipsEmptyRows()
    {
        repository
            .Setup(item => item.GetListAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync([
                new UserExternalLogin
                {
                    UserId = 42,
                    Provider = AppleAuthService.Provider,
                    RefreshToken = "apple-refresh-token",
                },
                new UserExternalLogin
                {
                    UserId = 42,
                    Provider = AppleAuthService.Provider,
                    RefreshToken = null,
                },
            ]);
        var hook = CreateHook();

        await hook.RevokeAsync(new User { Id = 42 });

        appleSignInClient.Verify(
            client => client.RevokeRefreshTokenAsync("apple-refresh-token"), Times.Once);
    }

    [Fact]
    public async Task RevokeAsync_ProviderFailureIsLoggedAndDoesNotThrow()
    {
        repository
            .Setup(item => item.GetListAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync([
                new UserExternalLogin
                {
                    UserId = 42,
                    Provider = AppleAuthService.Provider,
                    RefreshToken = "apple-refresh-token",
                },
            ]);
        appleSignInClient
            .Setup(client => client.RevokeRefreshTokenAsync("apple-refresh-token"))
            .ThrowsAsync(new HttpRequestException("Apple unavailable"));
        var hook = CreateHook();

        var act = () => hook.RevokeAsync(new User { Id = 42 });

        await act.Should().NotThrowAsync();
    }

    private AppleExternalLoginTokenRevocationHook CreateHook()
    {
        return new AppleExternalLoginTokenRevocationHook(
            repository.Object,
            appleSignInClient.Object,
            NullLogger<AppleExternalLoginTokenRevocationHook>.Instance);
    }
}
