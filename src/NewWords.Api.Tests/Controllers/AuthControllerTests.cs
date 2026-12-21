using System.Reflection;
using Api.Framework.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using NewWords.Api.Controllers;
using NewWords.Api.Models;
using NewWords.Api.Models.DTOs.Auth;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Controllers;

public class AuthControllerTests
{
    private static readonly JwtConfig JwtConfig = new()
    {
        Issuer = "unit-tests",
        SymmetricSecurityKey = "unit-test-symmetric-security-key-0123456789",
        TokenExpiresInDays = 1,
    };

    [Fact]
    public async Task GoogleLogin_ForwardsRequestAndReturnsSession()
    {
        var authService = new Mock<IAuthService>();
        var request = new GoogleLoginRequest
        {
            IdToken = "google-token",
            NativeLanguage = "zh-CN",
            LearningLanguage = "en",
        };
        var session = new UserSession
        {
            Token = "jwt-token",
            UserId = 42,
            Email = "google@example.com",
            NativeLanguage = "zh-CN",
            CurrentLearningLanguage = "en",
        };
        authService
            .Setup(service => service.GoogleLoginAsync(request, JwtConfig))
            .ReturnsAsync(session);
        var controller = new AuthController(authService.Object, Options.Create(JwtConfig));

        var result = await controller.GoogleLogin(request);

        result.Successful.Should().BeTrue();
        result.Data.Should().BeSameAs(session);
        authService.Verify(service => service.GoogleLoginAsync(request, JwtConfig), Times.Once);
    }

    [Fact]
    public void GoogleLogin_IsAnonymousPostAction()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.GoogleLogin));

        method.Should().NotBeNull();
        method!.GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task AppleLogin_ForwardsRequestAndReturnsSession()
    {
        var authService = new Mock<IAuthService>();
        var request = new AppleLoginRequest
        {
            IdToken = "apple-token",
            AuthorizationCode = "authorization-code",
        };
        var session = new UserSession
        {
            Token = "jwt-token",
            UserId = 42,
            Email = "apple@example.com",
            NativeLanguage = "en",
            CurrentLearningLanguage = "en",
        };
        authService
            .Setup(service => service.AppleLoginAsync(request, JwtConfig))
            .ReturnsAsync(session);
        var controller = new AuthController(authService.Object, Options.Create(JwtConfig));

        var result = await controller.AppleLogin(request);

        result.Successful.Should().BeTrue();
        result.Data.Should().BeSameAs(session);
        authService.Verify(service => service.AppleLoginAsync(request, JwtConfig), Times.Once);
    }

    [Fact]
    public void AppleLogin_IsAnonymousPostAction()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.AppleLogin));

        method.Should().NotBeNull();
        method!.GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
    }
}
