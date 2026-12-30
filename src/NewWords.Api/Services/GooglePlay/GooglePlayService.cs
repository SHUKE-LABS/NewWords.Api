using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Google.Apis.AndroidPublisher.v3.Data;
using NewWords.Api.Constants;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services.GooglePlay
{
    /// <summary>
    /// Verifies a Google Play subscription and grants premium (issue #150). The Google API call
    /// lives behind <see cref="IGooglePlaySubscriptionClient"/>; this class owns the
    /// active-subscription decision, the ownership check and the entitlement grant.
    /// </summary>
    public partial class GooglePlayService(
        IGooglePlaySubscriptionClient client,
        IEntitlementService entitlementService,
        IStorePurchaseBindingService purchaseBindingService,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ILogger<GooglePlayService> logger)
        : IGooglePlayService
    {
        private const string StateActive = "SUBSCRIPTION_STATE_ACTIVE";
        private const string StateInGracePeriod = "SUBSCRIPTION_STATE_IN_GRACE_PERIOD";
        private const string StateCanceled = "SUBSCRIPTION_STATE_CANCELED";

        public async Task<EntitlementStatusDto> VerifyAndGrantAsync(int userId, string purchaseToken)
        {
            // Re-read per call so a Redis/ConfigManager change takes effect without a restart.
            var config = configuration.GetSection(GooglePlayConfig.SectionName).Get<GooglePlayConfig>()
                         ?? new GooglePlayConfig();
            if (!config.IsConfigured)
            {
                throw Reject(userId, "not configured",
                    "Google Play verification is not configured on the server.");
            }

            if (!PurchaseTokenPattern().IsMatch(purchaseToken))
            {
                throw Reject(userId, "malformed purchase token");
            }

            SubscriptionPurchaseV2? purchase;
            try
            {
                purchase = await client.GetSubscriptionAsync(config, purchaseToken);
            }
            catch (Exception exception)
            {
                // Unknown token, another package, bad credentials or a Google failure: none of them
                // may grant anything, and the detail stays in the log.
                throw Reject(userId, "Google Play API error", exception: exception);
            }

            if (purchase == null || !IsEntitledState(purchase))
            {
                throw Reject(userId, $"state {purchase?.SubscriptionState ?? "missing"}",
                    "The Google Play subscription is not active.");
            }

            var (productId, expiresAt) = GetLatestAllowedItem(purchase, config.GetAllowedProductIds());
            if (productId == null)
            {
                throw Reject(userId, "no allowed product with a valid expiry");
            }

            if (expiresAt <= timeProvider.GetUtcNow().ToUnixTimeSeconds())
            {
                throw Reject(userId, "expired", "The Google Play subscription is not active.");
            }

            var purchaseId = GetPurchaseId(purchaseToken);
            var replacedPurchaseId = string.IsNullOrEmpty(purchase.LinkedPurchaseToken)
                ? null
                : GetPurchaseId(purchase.LinkedPurchaseToken);
            if (!await OwnsPurchaseAsync(userId, purchaseId, replacedPurchaseId))
            {
                throw Reject(userId, "purchase owned by another account",
                    "The Google Play subscription belongs to another account.");
            }

            // A plan change with time proration can end earlier than the plan it replaces.
            await entitlementService.UpsertCurrentAsync(
                userId, expiresAt, EntitlementConstants.GooglePlayStore, purchaseId, productId,
                replacedPurchaseId);
            return await entitlementService.GetStatusAsync(userId);
        }

        /// <summary>
        /// The stored identity of a purchase token. Tokens are case-sensitive and have no
        /// documented maximum length, but <c>OriginalTransactionId</c> holds 255 characters and
        /// compares case-insensitively, so the SHA-256 is stored instead.
        /// </summary>
        internal static string GetPurchaseId(string purchaseToken)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(purchaseToken)));

        /// <summary>
        /// A plan change or resubscription gets a new token linked to the previous one; both must
        /// belong to the user. The linked token is checked first: a token's link never changes, so
        /// an owned token always has an owned link, and a rejected request binds nothing.
        /// </summary>
        private async Task<bool> OwnsPurchaseAsync(int userId, string purchaseId, string? replacedPurchaseId)
        {
            if (replacedPurchaseId != null
                && !await purchaseBindingService.EnsureOwnedAsync(
                    EntitlementConstants.GooglePlayStore, replacedPurchaseId, userId))
            {
                return false;
            }

            return await purchaseBindingService.EnsureOwnedAsync(
                EntitlementConstants.GooglePlayStore, purchaseId, userId);
        }

        /// <summary>
        /// A canceled subscription stays active until its expiry only when the user turned off
        /// auto-renewal; a system, developer or replacement cancellation ends it.
        /// </summary>
        private static bool IsEntitledState(SubscriptionPurchaseV2 purchase)
        {
            var context = purchase.CanceledStateContext;
            return purchase.SubscriptionState switch
            {
                StateActive or StateInGracePeriod => context == null,
                StateCanceled => context is
                {
                    UserInitiatedCancellation: not null,
                    SystemInitiatedCancellation: null,
                    DeveloperInitiatedCancellation: null,
                    ReplacementCancellation: null
                },
                _ => false
            };
        }

        /// <summary>
        /// The allowed line item that expires last, with its expiry in UNIX seconds. A pending plan
        /// change can list both the old and the new product; an item without a valid RFC 3339
        /// expiry is ignored.
        /// </summary>
        private static (string? ProductId, long ExpiresAt) GetLatestAllowedItem(
            SubscriptionPurchaseV2 purchase, IReadOnlySet<string> allowedProductIds)
        {
            (string? ProductId, long ExpiresAt) latest = (null, 0);
            foreach (var item in purchase.LineItems ?? [])
            {
                if (item?.ProductId == null || !allowedProductIds.Contains(item.ProductId)
                    || item.ExpiryTimeRaw == null || !Rfc3339Pattern().IsMatch(item.ExpiryTimeRaw)
                    || !DateTimeOffset.TryParse(item.ExpiryTimeRaw, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal, out var expiry))
                {
                    continue;
                }

                var expiresAt = expiry.ToUnixTimeSeconds();
                if (latest.ProductId == null || expiresAt > latest.ExpiresAt)
                {
                    latest = (item.ProductId, expiresAt);
                }
            }

            return latest;
        }

        private BusinessException Reject(
            int userId,
            string reason,
            string message = "Could not verify the Google Play purchase.",
            Exception? exception = null)
        {
            logger.LogWarning(exception, "Google Play verification rejected for user {UserId}: {Reason}",
                userId, reason);
            return new BusinessException(message, EntitlementConstants.GoogleVerificationFailedErrorCode);
        }

        [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,4096}\z")]
        private static partial Regex PurchaseTokenPattern();

        [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z")]
        private static partial Regex Rfc3339Pattern();
    }
}
