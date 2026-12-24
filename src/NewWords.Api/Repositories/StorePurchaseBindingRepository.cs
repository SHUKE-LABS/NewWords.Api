using Api.Framework;
using Microsoft.Extensions.Logging;
using NewWords.Api.Entities;
using NewWords.Api.Helpers;
using SqlSugar;

namespace NewWords.Api.Repositories;

public class StorePurchaseBindingRepository(
    ISqlSugarClient db,
    TimeProvider timeProvider,
    ILogger<StorePurchaseBindingRepository> logger) : IStorePurchaseBindingRepository
{
    public async Task<bool> EnsureOwnedAsync(string store, string originalTransactionId, int userId)
    {
        if (string.IsNullOrWhiteSpace(store) || string.IsNullOrWhiteSpace(originalTransactionId))
        {
            return false;
        }

        try
        {
            return await TransactionHelper.ExecuteInTransactionAsync(db, async () =>
            {
                var existing = await GetBindingAsync(store, originalTransactionId);
                if (existing != null)
                {
                    return existing.UserId == userId;
                }

                await db.Insertable(new StorePurchaseBinding
                {
                    Store = store,
                    OriginalTransactionId = originalTransactionId,
                    UserId = userId,
                    CreatedAt = timeProvider.GetUtcNow().ToUnixTimeSeconds()
                }).ExecuteCommandAsync();

                return true;
            }, logger);
        }
        catch (Exception exception) when (DuplicateKeyDetector.IsDuplicateKey(exception))
        {
            // The failed transaction has already been rolled back. The committed row is the
            // source of truth for the race winner; do not infer ownership from the exception.
            var existing = await GetBindingAsync(store, originalTransactionId);
            return existing?.UserId == userId;
        }
    }

    private async Task<StorePurchaseBinding?> GetBindingAsync(string store, string originalTransactionId)
    {
        var bindings = await db.Queryable<StorePurchaseBinding>()
            .Where(binding => binding.Store == store && binding.OriginalTransactionId == originalTransactionId)
            .Take(1)
            .ToListAsync();
        return bindings.FirstOrDefault();
    }
}
