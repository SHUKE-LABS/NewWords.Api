using Microsoft.Extensions.Configuration;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services.AppleAppStore
{
    /// <summary>
    /// Resolves the App Store environment and delegates the per-environment fetch+verify to
    /// <see cref="IAppStoreTransactionClient"/>. Owns only the environment-selection/fallback
    /// branch, which is unit-tested with a mocked client.
    /// </summary>
    public class AppleTransactionVerifier(
        IAppStoreTransactionClient client,
        IConfiguration configuration,
        ILogger<AppleTransactionVerifier> logger)
        : IAppleTransactionVerifier
    {
        public async Task<AppleVerifiedTransaction> VerifyAsync(string transactionId)
        {
            // Re-read on each call so a Redis/ConfigManager change to the pinned environment takes
            // effect without a restart, consistent with the free-word cap.
            var pinned = configuration["AppStore:Environment"];

            if (string.Equals(pinned, "Sandbox", StringComparison.OrdinalIgnoreCase))
            {
                return await client.GetVerifiedTransactionAsync(AppleEnv.Sandbox, transactionId);
            }

            if (string.Equals(pinned, "Production", StringComparison.OrdinalIgnoreCase))
            {
                return await client.GetVerifiedTransactionAsync(AppleEnv.Production, transactionId);
            }

            // Unset: query Production first, then fall back to Sandbox when Apple reports the
            // transaction is unknown there or Production is not yet accepting this app's key.
            try
            {
                return await client.GetVerifiedTransactionAsync(AppleEnv.Production, transactionId);
            }
            catch (AppleProductionUnauthorizedException)
            {
                logger.LogWarning(
                    "Apple App Store Production returned HTTP 401 for transaction {TransactionId}; trying Sandbox",
                    transactionId);
                return await client.GetVerifiedTransactionAsync(AppleEnv.Sandbox, transactionId);
            }
            catch (AppleTransactionNotFoundException)
            {
                return await client.GetVerifiedTransactionAsync(AppleEnv.Sandbox, transactionId);
            }
        }
    }
}
