using Api.Framework.Helper;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services;

public sealed class PasswordVerificationService(IUserRepository userRepository)
    : IPasswordVerificationService
{
    public async Task<bool> VerifyAsync(User user, string password)
    {
        // bcrypt hashes are prefixed with "$2"; legacy hashes are plain SHA256 hex.
        if (user.PasswordHash.StartsWith("$2", StringComparison.Ordinal))
        {
            return BCrypt.Net.BCrypt.Verify(password, user.PasswordHash);
        }

        // Legacy single-round SHA256. On successful verification, transparently
        // upgrade the stored hash to bcrypt so users migrate over time.
        var isLegacyValid = user.PasswordHash.Equals(
            CommonHelper.CalculateSha256Hash(password + user.Salt),
            StringComparison.Ordinal);
        if (isLegacyValid)
        {
            var verifiedHash = user.PasswordHash;
            var upgradedHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11);
            user.PasswordHash = upgradedHash;
            // Only while the verified hash is still stored, so a password reset in between is kept.
            await userRepository.UpdateAsync(
                _ => new User { PasswordHash = upgradedHash },
                candidate => candidate.Id == user.Id && candidate.PasswordHash == verifiedHash);
        }

        return isLegacyValid;
    }
}
