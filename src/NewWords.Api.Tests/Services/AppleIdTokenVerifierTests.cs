using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppleIdTokenVerifierTests : IDisposable
{
    private readonly AppleTestTokens tokens = new();
    private readonly RecordingHttpHandler handler;
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly AppleIdTokenVerifier verifier;

    public AppleIdTokenVerifierTests()
    {
        handler = new RecordingHttpHandler(_ => RecordingHttpHandler.Json(tokens.JwksJson));
        verifier = new AppleIdTokenVerifier(
            new HttpClient(handler),
            cache,
            Options.Create(new AppleSignInOptions { ClientId = AppleTestTokens.ClientId }),
            TimeProvider.System);
    }

    [Fact]
    public async Task VerifyAsync_ValidToken_ReturnsClaimsAndCachesJwks()
    {
        var payload = await verifier.VerifyAsync(tokens.Create(email: "Someone@Example.com"));
        await verifier.VerifyAsync(tokens.Create());

        payload.Subject.Should().Be("apple-subject");
        payload.Email.Should().Be("Someone@Example.com");
        payload.EmailVerified.Should().BeTrue();
        payload.IsPrivateEmail.Should().BeFalse();
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Method.Should().Be(HttpMethod.Get);
        handler.Requests[0].Uri.ToString().Should().Be(AppleIdTokenVerifier.KeysEndpoint);
    }

    [Fact]
    public async Task VerifyAsync_RelayClaimOrRelayDomainReportsPrivateEmail()
    {
        var flagged = await verifier.VerifyAsync(
            tokens.Create(emailVerified: true, isPrivateEmail: true));
        var relayDomain = await verifier.VerifyAsync(
            tokens.Create(email: "abc123@privaterelay.appleid.com"));

        flagged.IsPrivateEmail.Should().BeTrue();
        relayDomain.IsPrivateEmail.Should().BeTrue();
    }

    [Theory]
    [InlineData("wrong audience")]
    [InlineData("wrong issuer")]
    [InlineData("expired")]
    [InlineData("bad signature")]
    public async Task VerifyAsync_InvalidToken_ReturnsHandledError(string defect)
    {
        using var otherKey = System.Security.Cryptography.RSA.Create(2048);
        var token = defect switch
        {
            "wrong audience" => tokens.Create(audience: "com.example.other"),
            "wrong issuer" => tokens.Create(issuer: "https://accounts.google.com"),
            "expired" => tokens.Create(expires: DateTime.UtcNow.AddHours(-1)),
            "bad signature" => tokens.Create(signingKey: otherKey),
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };

        var act = () => verifier.VerifyAsync(token);

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("Invalid or expired sign-in ID token");
    }

    [Fact]
    public async Task VerifyAsync_GarbageToken_DoesNotFetchKeys()
    {
        var act = () => verifier.VerifyAsync("garbage");

        await act.Should().ThrowAsync<BusinessException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public void IsAppleIssued_OnlyReadsIssuerForRouting()
    {
        AppleIdTokenVerifier.IsAppleIssued(tokens.Create()).Should().BeTrue();
        AppleIdTokenVerifier.IsAppleIssued(
            tokens.Create(issuer: "https://accounts.google.com")).Should().BeFalse();
        AppleIdTokenVerifier.IsAppleIssued("garbage").Should().BeFalse();
        AppleIdTokenVerifier.IsAppleIssued(null).Should().BeFalse();
    }

    public void Dispose()
    {
        cache.Dispose();
        tokens.Dispose();
    }
}
