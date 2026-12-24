using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public class StorePurchaseBindingService(IStorePurchaseBindingRepository repository)
    : IStorePurchaseBindingService
{
    public Task<bool> EnsureOwnedAsync(string store, string originalTransactionId, int userId)
    {
        return repository.EnsureOwnedAsync(store, originalTransactionId, userId);
    }
}
