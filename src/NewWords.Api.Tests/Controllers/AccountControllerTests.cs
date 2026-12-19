using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NewWords.Api.Services.interfaces;
using NewWords.Api.Controllers;
using Xunit;

namespace NewWords.Api.Tests.Controllers;

public class AccountControllerTests
{
    [Fact]
    public async Task DeleteAccount_ForwardsAuthenticatedUserId()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        deletionService.Setup(service => service.DeleteAccountAsync(42)).ReturnsAsync(true);
        var controller = CreateController(accountService, deletionService, "42");

        var result = await controller.DeleteAccount();

        result.Successful.Should().BeTrue();
        deletionService.Verify(service => service.DeleteAccountAsync(42), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_WithInvalidClaim_ThrowsBusinessException()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var controller = CreateController(accountService, deletionService, "not-an-id");

        var act = () => controller.DeleteAccount();

        await act.Should().ThrowAsync<NewWords.Api.Exceptions.BusinessException>()
            .WithMessage("Invalid user ID.");
        deletionService.Verify(service => service.DeleteAccountAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public void DeleteAccount_HasExactRouteAndControllerRequiresAuthorization()
    {
        var method = typeof(AccountController).GetMethod(nameof(AccountController.DeleteAccount));
        var route = method!.GetCustomAttribute<HttpDeleteAttribute>();

        route.Should().NotBeNull();
        route!.Template.Should().Be("/account/delete");
        typeof(AccountController).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
    }

    private static AccountController CreateController(
        Mock<IAccountService> accountService,
        Mock<IAccountDeletionService> deletionService,
        string userId)
    {
        var controller = new AccountController(accountService.Object, deletionService.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId)],
                        "test"))
                }
            }
        };

        return controller;
    }
}
