using System.Linq;
using Api.Framework;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.AppleAppStore;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AppStorePurchaseConcurrencyTests
{
    [Fact]
    public async Task VerifyAndGrant_ConcurrentAccounts_OnlyOneReceivesPremium()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"newwords-appstore-{Guid.NewGuid():N}.db");
        var expiresMs = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds();

        try
        {
            using var schemaDb = CreateDatabase(databasePath);
            schemaDb.Ado.ExecuteCommand("""
                CREATE TABLE UserEntitlements (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserId INTEGER NOT NULL UNIQUE,
                    PremiumExpiresAt INTEGER,
                    Store TEXT,
                    OriginalTransactionId TEXT,
                    ProductId TEXT,
                    CreatedAt INTEGER NOT NULL,
                    UpdatedAt INTEGER NOT NULL
                );
                CREATE TABLE StorePurchaseBinding (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Store TEXT NOT NULL,
                    OriginalTransactionId TEXT NOT NULL,
                    UserId INTEGER NOT NULL,
                    CreatedAt INTEGER NOT NULL,
                    UNIQUE (Store, OriginalTransactionId)
                );
                CREATE INDEX IX_StorePurchaseBinding_UserId ON StorePurchaseBinding (UserId);
                """);

            using var firstDb = CreateDatabase(databasePath);
            using var secondDb = CreateDatabase(databasePath);
            var firstService = CreateAppStoreService(firstDb, 1, expiresMs);
            var secondService = CreateAppStoreService(secondDb, 2, expiresMs);

            var outcomes = await Task.WhenAll(
                Task.Run(() => VerifyAsync(firstService, 1)),
                Task.Run(() => VerifyAsync(secondService, 2)));

            outcomes.Count(outcome => outcome.Succeeded).Should().Be(1);
            outcomes.Count(outcome => !outcome.Succeeded).Should().Be(1);
            outcomes.Where(outcome => !outcome.Succeeded)
                .Should().ContainSingle(outcome =>
                    outcome.ErrorCode == EntitlementConstants.AppleVerificationFailedErrorCode);

            var bindings = await schemaDb.Queryable<StorePurchaseBinding>().ToListAsync();
            bindings.Should().ContainSingle();
            var entitlements = await schemaDb.Queryable<UserEntitlement>().ToListAsync();
            entitlements.Should().ContainSingle();
            entitlements[0].UserId.Should().Be(bindings[0].UserId);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    private static async Task<RequestOutcome> VerifyAsync(AppStoreService service, int userId)
    {
        try
        {
            await service.VerifyAndGrantAsync(userId, "transaction-1");
            return new RequestOutcome(true, null);
        }
        catch (BusinessException exception)
        {
            return new RequestOutcome(false, exception.ErrorCode);
        }
    }

    private static AppStoreService CreateAppStoreService(
        SqlSugarClient db,
        int userId,
        long expiresMs)
    {
        var verifier = new Mock<IAppleTransactionVerifier>();
        verifier
            .Setup(item => item.VerifyAsync("transaction-1"))
            .ReturnsAsync(new AppleVerifiedTransaction(
                "original-1",
                EntitlementConstants.AppleMonthlyProductId,
                expiresMs,
                0));

        var userWords = new Mock<IUserWordRepository>();
        userWords
            .Setup(item => item.GetUserWordsCountAsync(userId, null))
            .ReturnsAsync(0);
        var entitlementService = new EntitlementService(
            new RepositoryBase<UserEntitlement>(db),
            userWords.Object,
            new ConfigurationBuilder().Build());
        var bindingRepository = new StorePurchaseBindingRepository(
            db,
            TimeProvider.System,
            NullLogger<StorePurchaseBindingRepository>.Instance);

        return new AppStoreService(
            verifier.Object,
            entitlementService,
            new StorePurchaseBindingService(bindingRepository));
    }

    private static SqlSugarClient CreateDatabase(string databasePath)
    {
        return new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = $"DataSource={databasePath};Default Timeout=30",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = false
        });
    }

    private readonly record struct RequestOutcome(bool Succeeded, int? ErrorCode);
}
