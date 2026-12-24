using NewWords.Api.Entities;

namespace NewWords.Api.Services.interfaces;

public interface IPasswordVerificationService
{
    Task<bool> VerifyAsync(User user, string password);
}
