namespace NewWords.Api.Services.interfaces;

public interface IEmailVerificationService
{
    Task SendVerificationEmailAsync(int userId, CancellationToken cancellationToken = default);

    Task VerifyEmailAsync(string token, CancellationToken cancellationToken = default);
}
