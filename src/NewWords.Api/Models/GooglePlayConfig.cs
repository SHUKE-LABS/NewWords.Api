namespace NewWords.Api.Models
{
    /// <summary>
    /// Google Play purchase verification settings, bound from the <c>GooglePlay</c> configuration
    /// section (appsettings / env / Redis). Not validated at boot: while a value is empty or still
    /// the committed placeholder, the verification endpoint refuses every purchase.
    /// </summary>
    public class GooglePlayConfig
    {
        public const string SectionName = "GooglePlay";

        /// <summary>The Android application ID the purchase must belong to.</summary>
        public string PackageName { get; set; } = string.Empty;

        /// <summary>The Play service-account JSON key file, base64-encoded.</summary>
        public string ServiceAccountJsonB64 { get; set; } = string.Empty;

        /// <summary>
        /// Comma-separated subscription product IDs that grant premium. A single string, so the
        /// deploy can substitute it like the other placeholders.
        /// </summary>
        public string AllowedProductIds { get; set; } = string.Empty;

        public bool IsConfigured =>
            !IsUnset(PackageName) && !IsUnset(ServiceAccountJsonB64) && GetAllowedProductIds().Count > 0;

        public IReadOnlySet<string> GetAllowedProductIds()
        {
            return IsUnset(AllowedProductIds)
                ? new HashSet<string>()
                : AllowedProductIds
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.Ordinal);
        }

        // Empty or still the committed ALL_CAPS placeholder.
        private static bool IsUnset(string value)
            => string.IsNullOrWhiteSpace(value) || value.StartsWith("GOOGLE_PLAY_", StringComparison.Ordinal);
    }
}
