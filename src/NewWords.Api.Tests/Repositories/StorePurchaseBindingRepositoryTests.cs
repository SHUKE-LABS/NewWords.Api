using System.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Repositories;

public class StorePurchaseBindingRepositoryTests
{
    [Fact]
    public async Task EnsureOwnedAsync_ConcurrentAccounts_OnlyOneOwnsThePurchase()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"newwords-store-purchase-{Guid.NewGuid():N}.db");

        try
        {
            using var schemaDb = CreateDatabase(databasePath);
            schemaDb.Ado.ExecuteCommand("""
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
            var firstRepository = CreateRepository(firstDb);
            var secondRepository = CreateRepository(secondDb);

            var results = await Task.WhenAll(
                Task.Run(() => firstRepository.EnsureOwnedAsync("appstore", "original-1", 1)),
                Task.Run(() => secondRepository.EnsureOwnedAsync("appstore", "original-1", 2)));

            results.Count(result => result).Should().Be(1);
            results.Count(result => !result).Should().Be(1);

            var bindings = await schemaDb.Queryable<StorePurchaseBinding>().ToListAsync();
            bindings.Should().ContainSingle();
            bindings[0].Store.Should().Be("appstore");
            bindings[0].OriginalTransactionId.Should().Be("original-1");
            new[] { 1, 2 }.Should().Contain(bindings[0].UserId);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task EnsureOwnedAsync_AfterOwnerBindingIsDeleted_AllowsAnotherAccount()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"newwords-store-purchase-{Guid.NewGuid():N}.db");

        try
        {
            using var db = CreateDatabase(databasePath);
            db.Ado.ExecuteCommand("""
                CREATE TABLE StorePurchaseBinding (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Store TEXT NOT NULL,
                    OriginalTransactionId TEXT NOT NULL,
                    UserId INTEGER NOT NULL,
                    CreatedAt INTEGER NOT NULL,
                    UNIQUE (Store, OriginalTransactionId)
                );
                """);
            var repository = CreateRepository(db);

            (await repository.EnsureOwnedAsync("appstore", "original-2", 1)).Should().BeTrue();
            await db.Deleteable<StorePurchaseBinding>()
                .Where(binding => binding.UserId == 1)
                .ExecuteCommandAsync();

            (await repository.EnsureOwnedAsync("appstore", "original-2", 2)).Should().BeTrue();
            var binding = await db.Queryable<StorePurchaseBinding>().SingleAsync();
            binding.UserId.Should().Be(2);
        }
        finally
        {
            File.Delete(databasePath);
        }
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

    private static StorePurchaseBindingRepository CreateRepository(SqlSugarClient db)
    {
        return new StorePurchaseBindingRepository(
            db,
            TimeProvider.System,
            NullLogger<StorePurchaseBindingRepository>.Instance);
    }
}
