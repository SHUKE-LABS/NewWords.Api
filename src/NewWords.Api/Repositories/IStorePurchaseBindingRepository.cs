namespace NewWords.Api.Repositories;

public interface IStorePurchaseBindingRepository
{
    /// <summary>
    /// Binds a purchase identity to the first account that verifies it. Returns false when the
    /// identity is already bound to another account.
    /// </summary>
    Task<bool> EnsureOwnedAsync(string store, string originalTransactionId, int userId);
}
