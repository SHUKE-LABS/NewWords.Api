using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Services.AppleAppStore;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppStoreTransactionClientTests
{
    private const int UserId = 42;
    private const string TransactionId = "txn-123";
    private const string BundleId = "com.example";
    private const string OriginalTransactionId = "orig-test";
    private const string ProductId = "com.example.premium.monthly";

    private const string TestSigningKey = """
        -----BEGIN PRIVATE KEY-----
        MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgSpP55ELdXswj9JRZ
        APRwtTfS4CNRqpKIs+28rNHiPAqhRANCAASs8nLES7b+goKslppNVOurf0MonZdw
        3pb6TxS8Z/5j+UNY1sWK1ChxpuwNS9I3R50cfdQo/lA9PPhw6XIg8ytd
        -----END PRIVATE KEY-----
        """;

    [Fact]
    public async Task ProductionUnauthorizedWithEmptyBody_FallsBackAndGrantsPremium()
    {
        await AssertFallbackGrantsPremiumAsync(
            HttpStatusCode.Unauthorized,
            string.Empty);
    }

    [Fact]
    public async Task ProductionUnauthorizedWithNonJsonBody_FallsBackAndGrantsPremium()
    {
        await AssertFallbackGrantsPremiumAsync(
            HttpStatusCode.Unauthorized,
            "not json");
    }

    [Fact]
    public async Task ProductionUnauthorizedWithAppleErrorBody_FallsBackAndGrantsPremium()
    {
        await AssertFallbackGrantsPremiumAsync(
            HttpStatusCode.Unauthorized,
            "{\"errorCode\":4010000,\"errorMessage\":\"not authorized\"}");
    }

    [Fact]
    public async Task ProductionTransactionNotFound_FallsBackAndGrantsPremium()
    {
        await AssertFallbackGrantsPremiumAsync(
            HttpStatusCode.NotFound,
            "{\"errorCode\":4040010,\"errorMessage\":\"transaction not found\"}");
    }

    [Fact]
    public async Task ProductionServerErrorWithEmptyBody_RejectsWithoutSandboxRequest()
    {
        var fixture = SignedTransactionFixture.Create();
        using var context = CreateContext(
            fixture,
            _ => RecordingHttpHandler.Json(string.Empty, HttpStatusCode.InternalServerError));

        var act = () => context.Service.VerifyAndGrantAsync(UserId, TransactionId);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
        context.Handler.Requests.Should().ContainSingle();
        context.Handler.Requests[0].Uri.Host.Should().NotContain("sandbox");
        context.EntitlementMock.Verify(
            entitlement => entitlement.UpsertAsync(
                It.IsAny<int>(),
                It.IsAny<long?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task ProductionTimeout_RejectsWithoutSandboxRequest()
    {
        var fixture = SignedTransactionFixture.Create();
        using var context = CreateContext(
            fixture,
            _ => throw new TaskCanceledException("production timed out"));

        var act = () => context.Service.VerifyAndGrantAsync(UserId, TransactionId);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
        context.Handler.Requests.Should().ContainSingle();
        context.Handler.Requests[0].Uri.Host.Should().NotContain("sandbox");
        context.EntitlementMock.Verify(
            entitlement => entitlement.UpsertAsync(
                It.IsAny<int>(),
                It.IsAny<long?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task ProductionAndSandboxUnauthorized_RejectsWithoutUnhandledJsonException()
    {
        var fixture = SignedTransactionFixture.Create();
        using var context = CreateContext(
            fixture,
            _ => RecordingHttpHandler.Json(string.Empty, HttpStatusCode.Unauthorized));

        var act = () => context.Service.VerifyAndGrantAsync(UserId, TransactionId);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
        context.Handler.Requests.Should().HaveCount(2);
        context.Handler.Requests[0].Uri.Host.Should().NotContain("sandbox");
        context.Handler.Requests[1].Uri.Host.Should().Contain("sandbox");
        context.EntitlementMock.Verify(
            entitlement => entitlement.UpsertAsync(
                It.IsAny<int>(),
                It.IsAny<long?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public void DefaultClient_UsesAppleRootCertificateAndOnlineChecks()
    {
        using var httpClient = new HttpClient(new HttpClientHandler());
        var client = new AppStoreTransactionClient(
            CreateConfiguration(),
            new SingleHttpClientFactory(httpClient));

        var type = typeof(AppStoreTransactionClient);
        var rootOverride = type
            .GetField("appleRootCertificateOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(client);
        var onlineChecks = type
            .GetField("enableOnlineChecks", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(client);
        var rootCertificate = (Lazy<byte[]>)type
            .GetField("AppleRootCertificate", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

        rootOverride.Should().BeNull();
        onlineChecks.Should().Be(true);
        rootCertificate.Value.Should().Equal(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Certificates", "AppleRootCA-G3.cer")));
    }

    private static async Task AssertFallbackGrantsPremiumAsync(
        HttpStatusCode productionStatus,
        string productionBody)
    {
        var fixture = SignedTransactionFixture.Create();
        using var context = CreateContext(
            fixture,
            request => IsSandbox(request)
                ? TransactionResponse(fixture.SignedTransaction)
                : RecordingHttpHandler.Json(productionBody, productionStatus));

        var result = await context.Service.VerifyAndGrantAsync(UserId, TransactionId);

        result.Should().BeSameAs(context.ExpectedStatus);
        context.Handler.Requests.Should().HaveCount(2);
        context.Handler.Requests[0].Uri.Host.Should().NotContain("sandbox");
        context.Handler.Requests[1].Uri.Host.Should().Contain("sandbox");
        context.EntitlementMock.Verify(
            entitlement => entitlement.UpsertAsync(
                UserId,
                fixture.ExpiresDateMs / 1000,
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                ProductId),
            Times.Once);
    }

    private static TestContext CreateContext(
        SignedTransactionFixture fixture,
        Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new RecordingHttpHandler(respond);
        var httpClient = new HttpClient(new AppStoreUnauthorizedResponseHandler(handler));
        var configuration = CreateConfiguration();
        var transactionClient = new AppStoreTransactionClient(
            configuration,
            new SingleHttpClientFactory(httpClient),
            fixture.RootCertificate,
            enableOnlineChecks: false);
        var transactionVerifier = new AppleTransactionVerifier(
            transactionClient,
            configuration,
            NullLogger<AppleTransactionVerifier>.Instance);

        var entitlementMock = new Mock<IEntitlementService>();
        var expectedStatus = new EntitlementStatusDto
        {
            Plan = "premium",
            PremiumPeriod = EntitlementConstants.MonthlyPremiumPeriod
        };
        entitlementMock.Setup(entitlement => entitlement.GetStatusAsync(UserId))
            .ReturnsAsync(expectedStatus);

        var purchaseBindingMock = new Mock<IStorePurchaseBindingService>();
        purchaseBindingMock.Setup(binding => binding.EnsureOwnedAsync(
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                UserId))
            .ReturnsAsync(true);

        return new TestContext(
            new AppStoreService(transactionVerifier, entitlementMock.Object, purchaseBindingMock.Object),
            expectedStatus,
            entitlementMock,
            handler,
            httpClient);
    }

    private static IConfiguration CreateConfiguration()
    {
        var settings = new Dictionary<string, string?>
        {
            ["AppStore:BundleId"] = BundleId,
            ["AppStore:KeyId"] = "TEST123456",
            ["AppStore:IssuerId"] = "99b16628-15e4-4668-972c-d7934e8838b6",
            ["AppStore:PrivateKey"] = TestSigningKey
        };
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private static bool IsSandbox(HttpRequestMessage request)
        => request.RequestUri?.Host.Contains("sandbox", StringComparison.OrdinalIgnoreCase) == true;

    private static HttpResponseMessage TransactionResponse(string signedTransaction)
        => RecordingHttpHandler.Json(
            JsonSerializer.Serialize(new { signedTransactionInfo = signedTransaction }));

    private sealed class TestContext(
        AppStoreService service,
        EntitlementStatusDto expectedStatus,
        Mock<IEntitlementService> entitlementMock,
        RecordingHttpHandler handler,
        HttpClient httpClient) : IDisposable
    {
        public AppStoreService Service { get; } = service;
        public EntitlementStatusDto ExpectedStatus { get; } = expectedStatus;
        public Mock<IEntitlementService> EntitlementMock { get; } = entitlementMock;
        public RecordingHttpHandler Handler { get; } = handler;

        public void Dispose()
        {
            httpClient.Dispose();
        }
    }

    private sealed class SingleHttpClientFactory(HttpClient httpClient) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            name.Should().Be(AppStoreTransactionClient.HttpClientName);
            return httpClient;
        }
    }

    private sealed class SignedTransactionFixture(
        byte[] rootCertificate,
        string signedTransaction,
        long expiresDateMs)
    {
        public byte[] RootCertificate { get; } = rootCertificate;
        public string SignedTransaction { get; } = signedTransaction;
        public long ExpiresDateMs { get; } = expiresDateMs;

        public static SignedTransactionFixture Create()
        {
            using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var root = CreateCertificate(
                "CN=Test App Store Root",
                rootKey,
                issuer: null,
                isCertificateAuthority: true);

            using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var intermediate = CreateCertificate(
                "CN=Test App Store Intermediate",
                intermediateKey,
                root,
                isCertificateAuthority: true);

            using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var leaf = CreateCertificate(
                "CN=Test App Store Leaf",
                leafKey,
                intermediate,
                isCertificateAuthority: false);

            var expiresDateMs = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds();
            var header = new
            {
                alg = "ES256",
                x5c = new[]
                {
                    Convert.ToBase64String(leaf.Export(X509ContentType.Cert)),
                    Convert.ToBase64String(intermediate.Export(X509ContentType.Cert)),
                    Convert.ToBase64String(root.Export(X509ContentType.Cert))
                }
            };
            var payload = new
            {
                environment = "Sandbox",
                bundleId = BundleId,
                originalTransactionId = OriginalTransactionId,
                productId = ProductId,
                expiresDate = expiresDateMs,
                revocationDate = 0L,
                signedDate = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            var headerPart = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header));
            var payloadPart = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
            var signingInput = $"{headerPart}.{payloadPart}";
            var signature = leafKey.SignData(
                Encoding.UTF8.GetBytes(signingInput),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

            return new SignedTransactionFixture(
                root.Export(X509ContentType.Cert),
                $"{signingInput}.{Base64Url(signature)}",
                expiresDateMs);
        }

        private static X509Certificate2 CreateCertificate(
            string subject,
            ECDsa key,
            X509Certificate2? issuer,
            bool isCertificateAuthority)
        {
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
                isCertificateAuthority,
                hasPathLengthConstraint: isCertificateAuthority,
                pathLengthConstraint: isCertificateAuthority ? 1 : 0,
                critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                isCertificateAuthority
                    ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign
                    : X509KeyUsageFlags.DigitalSignature,
                critical: true));

            var notBefore = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var notAfter = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
            if (issuer == null)
            {
                return request.CreateSelfSigned(notBefore, notAfter);
            }

            var certificate = request.Create(
                issuer,
                notBefore,
                notAfter,
                RandomNumberGenerator.GetBytes(16));
            return certificate.CopyWithPrivateKey(key);
        }

        private static string Base64Url(byte[] value)
            => Convert.ToBase64String(value)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
    }
}
