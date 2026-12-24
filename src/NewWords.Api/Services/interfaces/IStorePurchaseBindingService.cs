namespace NewWords.Api.Services.interfaces;

/// <summary>
/// Binds a verified store purchase identity to exactly one account.
/// </summary>
public interface IStorePurchaseBindingService
{
    /// <summary>
    /// Returns false when the identity is already owned by another account. Re-verification by
    /// the owner is idempotent.
    /// </summary>
    Task<bool> EnsureOwnedAsync(string store, string originalTransactionId, int userId);
}
