namespace NewWords.Api.Services.interfaces;

public interface IAccountDeletionService
{
    Task<bool> DeleteAccountAsync(int userId);
}
