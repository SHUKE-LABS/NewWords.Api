using NewWords.Api.Models.DTOs.Account;

namespace NewWords.Api.Services.interfaces;

public interface IAccountDeletionService
{
    Task<bool> DeleteAccountAsync(int userId, DeleteAccountRequest? request = null);
}
