using System.Text;
using Google.Apis.AndroidPublisher.v3;
using Google.Apis.AndroidPublisher.v3.Data;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using NewWords.Api.Models;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services.GooglePlay
{
    /// <summary>
    /// Google Play Developer API boundary, authenticated only by the configured service-account
    /// key; it never falls back to Google Application Default Credentials.
    /// </summary>
    public class GooglePlaySubscriptionClient : IGooglePlaySubscriptionClient
    {
        public async Task<SubscriptionPurchaseV2> GetSubscriptionAsync(GooglePlayConfig config, string purchaseToken)
        {
            using var service = new AndroidPublisherService(new BaseClientService.Initializer
            {
                HttpClientInitializer = CreateCredential(config.ServiceAccountJsonB64),
                ApplicationName = "NewWords"
            });
            return await service.Purchases.Subscriptionsv2.Get(config.PackageName, purchaseToken).ExecuteAsync();
        }

        internal static GoogleCredential CreateCredential(string serviceAccountJsonB64)
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(serviceAccountJsonB64));
            var credential = GoogleCredential.FromJson(json);
            if (credential.UnderlyingCredential is not ServiceAccountCredential)
            {
                throw new InvalidOperationException("The Google Play credential is not a service-account key.");
            }

            return credential.CreateScoped(AndroidPublisherService.Scope.Androidpublisher);
        }
    }
}
