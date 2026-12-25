using NewWords.Api.Models.DTOs.Entitlement;

namespace NewWords.Api.Services.interfaces
{
    /// <summary>
    /// Verifies Google Play subscription purchases and grants premium (issue #150).
    /// </summary>
    public interface IGooglePlayService
    {
        /// <summary>
        /// Verifies the purchase token and, if it is an active subscription to an allowed product,
        /// grants/renews premium until its expiry. Returns the user's fresh entitlement status.
        /// Every other outcome grants nothing and throws a <c>BusinessException</c> with
        /// <see cref="Constants.EntitlementConstants.GoogleVerificationFailedErrorCode"/>.
        /// </summary>
        Task<EntitlementStatusDto> VerifyAndGrantAsync(int userId, string purchaseToken);
    }
}
