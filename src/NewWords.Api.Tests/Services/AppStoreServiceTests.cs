using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Services.AppleAppStore;
using NewWords.Api.Services.interfaces;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class AppStoreServiceTests
    {
        private readonly Mock<IAppleTransactionVerifier> _verifierMock = new();
        private readonly Mock<IEntitlementService> _entitlementMock = new();
        private readonly Mock<IStorePurchaseBindingService> _purchaseBindingMock = new();

        private const int UserId = 42;
        private const string TransactionId = "txn-123";
        private const string OriginalTransactionId = "orig-999";

        private AppStoreService CreateService(IAppleTransactionVerifier? verifier = null)
        {
            _purchaseBindingMock
                .Setup(binding => binding.EnsureOwnedAsync(
                    EntitlementConstants.AppleStore,
                    OriginalTransactionId,
                    UserId))
                .ReturnsAsync(true);

            return new(
                verifier ?? _verifierMock.Object,
                _entitlementMock.Object,
                _purchaseBindingMock.Object);
        }

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private void SetupVerified(AppleVerifiedTransaction transaction)
            => _verifierMock.Setup(v => v.VerifyAsync(TransactionId)).ReturnsAsync(transaction);

        [Fact]
        public async Task VerifyAndGrant_ActiveSubscription_UpsertsEntitlementWithSecondsStoreAndOriginalTxn()
        {
            var expiresMs = NowMs() + 30L * 24 * 60 * 60 * 1000; // ~30 days out
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                expiresMs,
                0));
            var expectedStatus = new EntitlementStatusDto
            {
                Plan = "premium",
                PremiumPeriod = EntitlementConstants.MonthlyPremiumPeriod
            };
            _entitlementMock.Setup(e => e.GetStatusAsync(UserId)).ReturnsAsync(expectedStatus);

            var service = CreateService();
            var result = await service.VerifyAndGrantAsync(UserId, TransactionId);

            result.Should().BeSameAs(expectedStatus);
            _purchaseBindingMock.Verify(binding => binding.EnsureOwnedAsync(
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                UserId), Times.Once);
            _entitlementMock.Verify(e => e.UpsertAsync(
                UserId,
                expiresMs / 1000,                       // stored as UNIX seconds
                EntitlementConstants.AppleStore,        // "appstore"
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId), Times.Once);
        }

        [Fact]
        public async Task VerifyAndGrant_YearlySubscription_ReturnsYearlyPeriodAndForwardsProductId()
        {
            var expiresMs = NowMs() + 365L * 24 * 60 * 60 * 1000;
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleYearlyProductId,
                expiresMs,
                0));
            var expectedStatus = new EntitlementStatusDto
            {
                Plan = "premium",
                PremiumPeriod = EntitlementConstants.YearlyPremiumPeriod
            };
            _entitlementMock.Setup(e => e.GetStatusAsync(UserId)).ReturnsAsync(expectedStatus);

            var result = await CreateService().VerifyAndGrantAsync(UserId, TransactionId);

            result.Should().BeSameAs(expectedStatus);
            _entitlementMock.Verify(e => e.UpsertAsync(
                UserId,
                expiresMs / 1000,
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                EntitlementConstants.AppleYearlyProductId), Times.Once);
        }

        [Fact]
        public async Task VerifyAndGrant_ProductionUnauthorizedThenSandboxTransaction_GrantsPremium()
        {
            var clientMock = new Mock<IAppStoreTransactionClient>();
            clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleProductionUnauthorizedException("production returned 401"));

            var expiresMs = NowMs() + 30L * 24 * 60 * 60 * 1000;
            var sandboxTransaction = new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                expiresMs,
                0);
            clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ReturnsAsync(sandboxTransaction);

            var verifier = new AppleTransactionVerifier(
                clientMock.Object,
                new ConfigurationBuilder().Build(),
                NullLogger<AppleTransactionVerifier>.Instance);
            var expectedStatus = new EntitlementStatusDto
            {
                Plan = "premium",
                PremiumPeriod = EntitlementConstants.MonthlyPremiumPeriod
            };
            _entitlementMock.Setup(e => e.GetStatusAsync(UserId)).ReturnsAsync(expectedStatus);

            var result = await CreateService(verifier).VerifyAndGrantAsync(UserId, TransactionId);

            result.Should().BeSameAs(expectedStatus);
            _entitlementMock.Verify(e => e.UpsertAsync(
                UserId,
                expiresMs / 1000,
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId), Times.Once);
            clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId), Times.Once);
            clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId), Times.Once);
        }

        [Fact]
        public async Task VerifyAndGrant_ExpiredSubscription_RejectsAndGrantsNothing()
        {
            var expiredMs = NowMs() - 1000;
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                expiredMs,
                0));

            var service = CreateService();
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
            _purchaseBindingMock.Verify(binding => binding.EnsureOwnedAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task VerifyAndGrant_RevokedTransaction_RejectsAndGrantsNothing()
        {
            var futureMs = NowMs() + 30L * 24 * 60 * 60 * 1000;
            // Not expired, but revoked (refunded) -> RevocationDate is set.
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                futureMs,
                NowMs()));

            var service = CreateService();
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
            _purchaseBindingMock.Verify(binding => binding.EnsureOwnedAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task VerifyAndGrant_TransactionNotFound_RejectsAndGrantsNothing()
        {
            _verifierMock.Setup(v => v.VerifyAsync(TransactionId))
                .ThrowsAsync(new AppleTransactionNotFoundException("unknown"));

            var service = CreateService();
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task VerifyAndGrant_ProductionAndSandboxUnauthorized_Rejects42902WithoutUpsertAndLogsWarning()
        {
            var clientMock = new Mock<IAppStoreTransactionClient>();
            clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId))
                .ThrowsAsync(new AppleProductionUnauthorizedException("production returned 401"));
            clientMock.Setup(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId))
                .ThrowsAsync(new AppleReceiptVerificationException("sandbox returned 401"));
            var logger = new RecordingLogger();
            var verifier = new AppleTransactionVerifier(
                clientMock.Object,
                new ConfigurationBuilder().Build(),
                logger);

            var service = CreateService(verifier);
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
            logger.Entries.Should().ContainSingle(entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("Production", StringComparison.Ordinal)
                && entry.Message.Contains(TransactionId, StringComparison.Ordinal));
            clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Production, TransactionId), Times.Once);
            clientMock.Verify(c => c.GetVerifiedTransactionAsync(AppleEnv.Sandbox, TransactionId), Times.Once);
        }

        [Fact]
        public async Task VerifyAndGrant_TamperedTransaction_RejectsAndGrantsNothing()
        {
            _verifierMock.Setup(v => v.VerifyAsync(TransactionId))
                .ThrowsAsync(new AppleReceiptVerificationException("bad signature"));

            var service = CreateService();
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task VerifyAndGrant_Restore_GrantsPremiumFromVerifiedRecord()
        {
            // Restore on a new device sends the current transaction id through the same path; the
            // grant must succeed and the fresh status returned.
            var expiresMs = NowMs() + 7L * 24 * 60 * 60 * 1000;
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                expiresMs,
                0));
            var premiumStatus = new EntitlementStatusDto
            {
                Plan = "premium",
                PremiumPeriod = EntitlementConstants.MonthlyPremiumPeriod,
                PremiumExpiresAt = expiresMs / 1000
            };
            _entitlementMock.Setup(e => e.GetStatusAsync(UserId)).ReturnsAsync(premiumStatus);

            var service = CreateService();
            var result = await service.VerifyAndGrantAsync(UserId, TransactionId);

            result.Plan.Should().Be("premium");
            result.PremiumPeriod.Should().Be(EntitlementConstants.MonthlyPremiumPeriod);
            _entitlementMock.Verify(e => e.UpsertAsync(
                UserId,
                expiresMs / 1000,
                EntitlementConstants.AppleStore,
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId), Times.Once);
            _entitlementMock.Verify(e => e.GetStatusAsync(UserId), Times.Once);
        }

        [Fact]
        public async Task VerifyAndGrant_PurchaseOwnedByAnotherAccount_RejectsWithoutChangingEntitlement()
        {
            var expiresMs = NowMs() + 30L * 24 * 60 * 60 * 1000;
            SetupVerified(new AppleVerifiedTransaction(
                OriginalTransactionId,
                EntitlementConstants.AppleMonthlyProductId,
                expiresMs,
                0));
            var service = CreateService();
            _purchaseBindingMock
                .Setup(binding => binding.EnsureOwnedAsync(
                    EntitlementConstants.AppleStore,
                    OriginalTransactionId,
                    UserId))
                .ReturnsAsync(false);
            var act = () => service.VerifyAndGrantAsync(UserId, TransactionId);

            (await act.Should().ThrowAsync<BusinessException>())
                .Which.ErrorCode.Should().Be(EntitlementConstants.AppleVerificationFailedErrorCode);
            _entitlementMock.Verify(e => e.UpsertAsync(
                It.IsAny<int>(), It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<string?>()), Times.Never);
            _entitlementMock.Verify(e => e.GetStatusAsync(It.IsAny<int>()), Times.Never);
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
