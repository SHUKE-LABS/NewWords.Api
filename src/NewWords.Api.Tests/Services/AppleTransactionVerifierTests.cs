using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Services.AppleAppStore;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class AppleTransactionVerifierTests
    {
        private readonly Mock<IAppStoreTransactionClient> _clientMock = new();
        private readonly RecordingLogger _logger = new();

        private const string TransactionId = "txn-abc";

        private static readonly AppleVerifiedTransaction ProdResult =
            new("orig-prod", EntitlementConstants.AppleMonthlyProductId, 111, 0);
        private static readonly AppleVerifiedTransaction SandboxResult =
            new("orig-sandbox", EntitlementConstants.AppleMonthlyProductId, 222, 0);

        private static IConfiguration Config(string? environment)
        {
            var dict = new Dictionary<string, string?>();
            if (environment != null)
            {
                dict["AppStore:Environment"] = environment;
            }
            return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
        }

        private AppleTransactionVerifier CreateVerifier(string? environment)
            => new(_clientMock.Object, Config(environment), _logger);

        [Fact]
        public async Task Unset_ProductionSucceeds_UsesProductionAndSkipsSandbox()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ReturnsAsync(ProdResult);

            var result = await CreateVerifier(environment: "").VerifyAsync(TransactionId);

            result.Should().BeSameAs(ProdResult);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Unset_ProductionNotFound_FallsBackToSandbox()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleTransactionNotFoundException("not in prod"));
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ReturnsAsync(SandboxResult);

            var result = await CreateVerifier(environment: "").VerifyAsync(TransactionId);

            result.Should().BeSameAs(SandboxResult);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId), Times.Once);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId), Times.Once);
        }

        [Fact]
        public async Task Unset_ProductionUnauthorized_FallsBackToSandboxAndLogsWarning()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleProductionUnauthorizedException("production rejected the key"));
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ReturnsAsync(SandboxResult);

            var result = await CreateVerifier(environment: "").VerifyAsync(TransactionId);

            result.Should().BeSameAs(SandboxResult);
            _logger.Entries.Should().ContainSingle(entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("Production", StringComparison.Ordinal)
                && entry.Message.Contains(TransactionId, StringComparison.Ordinal));
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId), Times.Once);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId), Times.Once);
        }

        [Fact]
        public async Task Unset_ProductionUnauthorizedAndSandboxUnauthorized_RejectsWithoutAnotherFallback()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleProductionUnauthorizedException("production rejected the key"));
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ThrowsAsync(new AppleReceiptVerificationException("sandbox rejected the key"));

            var act = () => CreateVerifier(environment: "").VerifyAsync(TransactionId);

            await act.Should().ThrowAsync<AppleReceiptVerificationException>();
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId), Times.Once);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId), Times.Once);
        }

        [Fact]
        public async Task Unset_ProductionVerificationError_DoesNotFallBackToSandbox()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleReceiptVerificationException("production returned 503"));

            var act = () => CreateVerifier(environment: "").VerifyAsync(TransactionId);

            await act.Should().ThrowAsync<AppleReceiptVerificationException>();
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Unset_ProductionTimeout_DoesNotFallBackToSandbox()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new TaskCanceledException("production timed out"));

            var act = () => CreateVerifier(environment: "").VerifyAsync(TransactionId);

            await act.Should().ThrowAsync<TaskCanceledException>();
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task PinnedSandbox_UsesSandboxOnly()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ReturnsAsync(SandboxResult);

            var result = await CreateVerifier(environment: "Sandbox").VerifyAsync(TransactionId);

            result.Should().BeSameAs(SandboxResult);
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task PinnedProduction_NotFound_DoesNotFallBack()
        {
            _clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleTransactionNotFoundException("not in prod"));

            var act = () => CreateVerifier(environment: "Production").VerifyAsync(TransactionId);

            await act.Should().ThrowAsync<AppleTransactionNotFoundException>();
            _clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, It.IsAny<string>()), Times.Never);
        }

        private sealed class RecordingLogger : ILogger<AppleTransactionVerifier>
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull
                => NoOpDisposable.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }

            private sealed class NoOpDisposable : IDisposable
            {
                public static readonly NoOpDisposable Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
