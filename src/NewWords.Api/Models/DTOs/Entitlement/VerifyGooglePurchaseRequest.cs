using System.ComponentModel.DataAnnotations;

namespace NewWords.Api.Models.DTOs.Entitlement
{
    /// <summary>
    /// Client request to verify a Google Play subscription purchase and (if valid and active)
    /// grant premium. Restore reuses this same request.
    /// </summary>
    public class VerifyGooglePurchaseRequest
    {
        /// <summary>The Play Billing purchase token.</summary>
        [Required]
        [StringLength(4096)]
        public string PurchaseToken { get; set; } = string.Empty;
    }
}
