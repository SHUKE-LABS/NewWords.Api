using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NewWords.Api.Models;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppleSignInClientTests : IDisposable
{
    private const string TeamId = "9KE8FSF9Z8";
    private const string KeyId = "F86549W9AY";

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ClientRecordingHttpHandler handler;
    private readonly AppleSignInClient client;

    public AppleSignInClientTests()
    {
        handler = new ClientRecordingHttpHandler(_ => ClientRecordingHttpHandler.Json("{}"));
        client = CreateClient(Convert.ToBase64String(Encoding.UTF8.GetBytes(key.ExportPkcs8PrivateKeyPem())));
    }

    private AppleSignInClient CreateClient(string privateKeyB64)
    {
        return new AppleSignInClient(
            new HttpClient(handler),
            Options.Create(new AppleSignInOptions
            {
                ClientId = AppleTestTokens.ClientId,
                TeamId = TeamId,
                KeyId = KeyId,
                PrivateKeyB64 = privateKeyB64,
            }),
            TimeProvider.System);
    }

    [Fact]
    public async Task CreateClientSecret_IsEs256JwtWithAppleClaims()
    {
        var secret = client.CreateClientSecret();
        var token = new JsonWebToken(secret);
        using var publicKey = ECDsa.Create(key.ExportParameters(false));
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(
            secret,
            new TokenValidationParameters
            {
                ValidIssuer = TeamId,
                ValidAudience = AppleSignInClient.ClientSecretAudience,
                IssuerSigningKey = new ECDsaSecurityKey(publicKey),
            });

        validation.IsValid.Should().BeTrue(validation.Exception?.Message);
        token.Alg.Should().Be("ES256");
        token.Kid.Should().Be(KeyId);
        token.Issuer.Should().Be(TeamId);
        token.Subject.Should().Be(AppleTestTokens.ClientId);
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_PostsCodeAndReturnsRefreshToken()
    {
        handler.Response = _ => ClientRecordingHttpHandler.Json(
            "{\"access_token\":\"access\",\"refresh_token\":\"refresh-123\"}");

        var refreshToken = await client.ExchangeAuthorizationCodeAsync("authorization-code");

        refreshToken.Should().Be("refresh-123");
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Method.Should().Be(HttpMethod.Post);
        handler.Requests[0].Uri.ToString().Should().Be(AppleSignInClient.TokenEndpoint);
        handler.Requests[0].Body.Should().Contain("client_id=com.shukebeta.newwords");
        handler.Requests[0].Body.Should().Contain("code=authorization-code");
        handler.Requests[0].Body.Should().Contain("grant_type=authorization_code");
        handler.Requests[0].Body.Should().Contain("client_secret=");
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_PostsStoredToken()
    {
        await client.RevokeRefreshTokenAsync("refresh-123");

        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Uri.ToString().Should().Be(AppleSignInClient.RevokeEndpoint);
        handler.Requests[0].Body.Should().Contain("token=refresh-123");
        handler.Requests[0].Body.Should().Contain("token_type_hint=refresh_token");
        handler.Requests[0].Body.Should().Contain("client_secret=");
    }

    [Fact]
    public async Task RevokeRefreshTokenAsync_AppleRejects_Throws()
    {
        handler.Response = _ => ClientRecordingHttpHandler.Json(
            "{\"error\":\"invalid_client\"}",
            HttpStatusCode.BadRequest);

        var act = () => client.RevokeRefreshTokenAsync("refresh-123");

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task TokenEndpoints_WithoutPrivateKey_ThrowWithoutCallingApple()
    {
        var unconfigured = CreateClient(string.Empty);

        var act = () => unconfigured.RevokeRefreshTokenAsync("refresh-123");

        await act.Should().ThrowAsync<InvalidOperationException>();
        handler.Requests.Should().BeEmpty();
    }

    public void Dispose()
    {
        key.Dispose();
    }

    private sealed class ClientRecordingHttpHandler(
        Func<HttpRequestMessage, HttpResponseMessage> initialResponse) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Response { get; set; } = initialResponse;

        public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!, body));
            return Response(request);
        }

        public static HttpResponseMessage Json(
            string json,
            HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json),
            };
        }
    }
}
