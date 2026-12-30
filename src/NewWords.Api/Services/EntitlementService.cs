using Api.Framework;
using Microsoft.Extensions.Configuration;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Repositories;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Services
{
    public class EntitlementService(
        IRepositoryBase<UserEntitlement> entitlementRepository,
        IUserWordRepository userWordRepository,
        IConfiguration configuration)
        : IEntitlementService
    {
        // Re-read on every access so a Redis/ConfigManager change is picked up without a
        // process restart. A missing or non-positive value falls back to the default.
        public int FreeWordCap
        {
            get
            {
                var configured = configuration.GetValue<int>(EntitlementConstants.FreeWordCapConfigKey);
                return configured > 0 ? configured : EntitlementConstants.DefaultFreeWordCap;
            }
        }

        public async Task<bool> IsPremiumAsync(int userId)
        {
            var entitlement = await entitlementRepository.GetFirstOrDefaultAsync(e => e.UserId == userId);
            return IsPremium(entitlement);
        }

        public async Task<EntitlementStatusDto> GetStatusAsync(int userId)
        {
            var entitlement = await entitlementRepository.GetFirstOrDefaultAsync(e => e.UserId == userId);
            var isPremium = IsPremium(entitlement);
            var savedWordCount = await userWordRepository.GetUserWordsCountAsync(userId, null);

            return new EntitlementStatusDto
            {
                Plan = isPremium ? "premium" : "free",
                PremiumPeriod = isPremium ? GetPremiumPeriod(entitlement?.ProductId) : null,
                PremiumExpiresAt = entitlement?.PremiumExpiresAt,
                SavedWordCount = savedWordCount,
                WordCap = FreeWordCap
            };
        }

        public Task UpsertAsync(
            int userId,
            long? premiumExpiresAt,
            string? store,
            string? originalTransactionId,
            string? productId)
            => UpsertAsync(userId, premiumExpiresAt, store, originalTransactionId, productId, _ => false);

        public Task UpsertCurrentAsync(
            int userId,
            long premiumExpiresAt,
            string store,
            string purchaseId,
            string productId,
            string? replacedPurchaseId)
            => UpsertAsync(userId, premiumExpiresAt, store, purchaseId, productId,
                existing => existing.Store == store
                            && existing.OriginalTransactionId != null
                            && (existing.OriginalTransactionId == purchaseId
                                || existing.OriginalTransactionId == replacedPurchaseId));

        private async Task UpsertAsync(
            int userId,
            long? premiumExpiresAt,
            string? store,
            string? originalTransactionId,
            string? productId,
            Func<UserEntitlement, bool> mayShorten)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var existing = await entitlementRepository.GetFirstOrDefaultAsync(e => e.UserId == userId);

            if (existing == null)
            {
                await entitlementRepository.InsertAsync(new UserEntitlement
                {
                    UserId = userId,
                    PremiumExpiresAt = premiumExpiresAt,
                    Store = store,
                    OriginalTransactionId = originalTransactionId,
                    ProductId = productId,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                return;
            }

            // A stale receipt must never reduce an existing manual grant or newer renewal. Leave
            // the complete row untouched so its original store metadata remains authoritative.
            if (!mayShorten(existing)
                && (!premiumExpiresAt.HasValue
                    || existing.PremiumExpiresAt.HasValue
                        && existing.PremiumExpiresAt.Value >= premiumExpiresAt.Value))
            {
                return;
            }

            existing.PremiumExpiresAt = premiumExpiresAt;
            existing.Store = store;
            existing.OriginalTransactionId = originalTransactionId;
            existing.ProductId = productId;
            existing.UpdatedAt = now;
            await entitlementRepository.UpdateAsync(existing);
        }

        private static string? GetPremiumPeriod(string? productId)
        {
            return productId switch
            {
                EntitlementConstants.AppleMonthlyProductId => EntitlementConstants.MonthlyPremiumPeriod,
                EntitlementConstants.AppleYearlyProductId => EntitlementConstants.YearlyPremiumPeriod,
                _ => null
            };
        }

        private static bool IsPremium(UserEntitlement? entitlement)
        {
            if (entitlement?.PremiumExpiresAt == null) return false;
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds() < entitlement.PremiumExpiresAt.Value;
        }
    }
}
