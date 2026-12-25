using Google.Apis.AndroidPublisher.v3.Data;
using NewWords.Api.Models;

namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Reads the authoritative <c>purchases.subscriptionsv2</c> record from the Google Play
    /// Developer API.
    /// </summary>
    public interface IGooglePlaySubscriptionClient
    {
        /// <summary>
        /// Returns the subscription for the token in the configured package. Throws when the
        /// credentials are unusable or Google rejects the token.
        /// </summary>
        Task<SubscriptionPurchaseV2> GetSubscriptionAsync(GooglePlayConfig config, string purchaseToken);
    }
}
