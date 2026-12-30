using NewWords.Api.Models.DTOs.Entitlement;

namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Server-side subscription entitlement (issue #37). Authoritative premium check, the
    /// configurable free-word cap, the status read path, and an upsert seam used after
    /// store-receipt verification and purchase binding.
    /// </summary>
    public interface IEntitlementService
    {
        /// <summary>
        /// True iff the user has a non-null, unexpired <c>PremiumExpiresAt</c>.
        /// </summary>
        Task<bool> IsPremiumAsync(int userId);

        /// <summary>
        /// The free (non-premium) saved-word cap, re-read from config on every access so a
        /// Redis/ConfigManager change takes effect without a redeploy. Falls back to
        /// <see cref="Constants.EntitlementConstants.DefaultFreeWordCap"/> when unset or invalid.
        /// </summary>
        int FreeWordCap { get; }

        /// <summary>
        /// Plan, premium expiry, current saved-word count, and the configured cap.
        /// </summary>
        Task<EntitlementStatusDto> GetStatusAsync(int userId);

        /// <summary>
        /// Insert or extend the user's entitlement row after a purchase is validated. An older
        /// receipt never shortens an existing expiry or replaces the row's metadata.
        /// </summary>
        Task UpsertAsync(
            int userId,
            long? premiumExpiresAt,
            string? store,
            string? originalTransactionId,
            string? productId);

        /// <summary>
        /// Like <see cref="UpsertAsync"/>, for a purchase whose live state was just read from the
        /// store. If the row holds the same purchase, or the one it replaces
        /// (<paramref name="replacedPurchaseId"/>), it is overwritten even when the new expiry is earlier.
        /// </summary>
        Task UpsertCurrentAsync(
            int userId,
            long premiumExpiresAt,
            string store,
            string purchaseId,
            string productId,
            string? replacedPurchaseId);
    }
}
