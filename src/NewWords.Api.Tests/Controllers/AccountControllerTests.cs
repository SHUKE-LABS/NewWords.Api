using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Account;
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
        deletionService
            .Setup(service => service.DeleteAccountAsync(42, null))
            .ReturnsAsync(true);
        var controller = CreateController(accountService, deletionService, "42");

        var result = await controller.DeleteAccount();

        result.Successful.Should().BeTrue();
        deletionService.Verify(
            service => service.DeleteAccountAsync(42, null),
            Times.Once);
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
        deletionService.Verify(
            service => service.DeleteAccountAsync(It.IsAny<int>(), It.IsAny<DeleteAccountRequest?>()),
            Times.Never);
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

    [Fact]
    public async Task DeleteAccount_ForwardsPasswordBody()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var request = new DeleteAccountRequest { Password = "correct-password" };
        deletionService.Setup(service => service.DeleteAccountAsync(42, request)).ReturnsAsync(true);
        var controller = CreateController(accountService, deletionService, "42");

        var result = await controller.DeleteAccount(request);

        result.Successful.Should().BeTrue();
        deletionService.Verify(service => service.DeleteAccountAsync(42, request), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_LegacyIdTokenBodyDoesNotSupplyPassword()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var request = JsonSerializer.Deserialize<DeleteAccountRequest>(
            "{\"idToken\":\"legacy-token\"}");
        request.Should().NotBeNull();
        request!.Password.Should().BeNull();
        deletionService.Setup(service => service.DeleteAccountAsync(42, request)).ReturnsAsync(true);
        var controller = CreateController(accountService, deletionService, "42");

        var result = await controller.DeleteAccount(request);

        result.Successful.Should().BeTrue();
        deletionService.Verify(service => service.DeleteAccountAsync(42, request), Times.Once);
    }

    [Fact]
    public async Task SendVerificationEmail_ForwardsAuthenticatedUserId()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var emailVerificationService = new Mock<IEmailVerificationService>();
        var controller = CreateController(
            accountService,
            deletionService,
            "42",
            emailVerificationService);

        var result = await controller.SendVerificationEmail(CancellationToken.None);

        result.Successful.Should().BeTrue();
        emailVerificationService.Verify(
            service => service.SendVerificationEmailAsync(42, CancellationToken.None),
            Times.Once);
    }

    [Fact]
    public async Task VerifyEmail_ReturnsHtmlSuccessPage()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var emailVerificationService = new Mock<IEmailVerificationService>();
        var controller = CreateController(
            accountService,
            deletionService,
            "42",
            emailVerificationService);

        var result = await controller.VerifyEmail("raw-token", CancellationToken.None);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.ContentType.Should().Be("text/html; charset=utf-8");
        content.Content.Should().Contain("Your NewWords email has been verified.");
        emailVerificationService.Verify(
            service => service.VerifyEmailAsync("raw-token", CancellationToken.None),
            Times.Once);
    }

    [Fact]
    public async Task VerifyEmail_HandlesBusinessFailureAsEscapedHtml()
    {
        var accountService = new Mock<IAccountService>();
        var deletionService = new Mock<IAccountDeletionService>();
        var emailVerificationService = new Mock<IEmailVerificationService>();
        emailVerificationService
            .Setup(service => service.VerifyEmailAsync("bad-token", CancellationToken.None))
            .ThrowsAsync(new BusinessException("<invalid token>"));
        var controller = CreateController(
            accountService,
            deletionService,
            "42",
            emailVerificationService);

        var result = await controller.VerifyEmail("bad-token", CancellationToken.None);

        var content = result.Should().BeOfType<ContentResult>().Subject;
        content.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        content.Content.Should().Contain("&lt;invalid token&gt;");
    }

    [Fact]
    public void VerifyEmail_IsAnonymousAndProducesHtml()
    {
        var method = typeof(AccountController).GetMethod(nameof(AccountController.VerifyEmail));

        method.Should().NotBeNull();
        method!.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<ProducesAttribute>()!.ContentTypes.Should().Contain("text/html");
    }

    private static AccountController CreateController(
        Mock<IAccountService> accountService,
        Mock<IAccountDeletionService> deletionService,
        string userId,
        Mock<IEmailVerificationService>? emailVerificationService = null)
    {
        var controller = new AccountController(
            accountService.Object,
            deletionService.Object,
            emailVerificationService?.Object ?? Mock.Of<IEmailVerificationService>(),
            Mock.Of<IPasswordResetService>(),
            Options.Create(new JwtConfig()),
            Mock.Of<ILogger<AccountController>>())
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
