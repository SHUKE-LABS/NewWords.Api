using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Api.Framework;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using Xunit;

namespace NewWords.Api.Tests.Services
{
    public class EntitlementServiceTests
    {
        private readonly Mock<IRepositoryBase<UserEntitlement>> _entitlementRepoMock = new();
        private readonly Mock<IUserWordRepository> _userWordRepoMock = new();

        private static IConfiguration BuildConfig(string? freeWordCap = null)
        {
            var dict = new Dictionary<string, string?>();
            if (freeWordCap != null)
            {
                dict[EntitlementConstants.FreeWordCapConfigKey] = freeWordCap;
            }
            return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
        }

        private EntitlementService CreateService(IConfiguration? configuration = null)
            => new(_entitlementRepoMock.Object, _userWordRepoMock.Object, configuration ?? BuildConfig());

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private void SetupEntitlement(UserEntitlement? entitlement)
            => _entitlementRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserEntitlement, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(entitlement);

        // ---- FreeWordCap ----

        [Fact]
        public void FreeWordCap_DefaultsWhenUnset()
        {
            var service = CreateService(BuildConfig(freeWordCap: null));
            service.FreeWordCap.Should().Be(EntitlementConstants.DefaultFreeWordCap);
        }

        [Fact]
        public void FreeWordCap_UsesConfiguredValue()
        {
            var service = CreateService(BuildConfig(freeWordCap: "1000"));
            service.FreeWordCap.Should().Be(1000);
        }

        [Fact]
        public void FreeWordCap_FallsBackWhenNonPositive()
        {
            var service = CreateService(BuildConfig(freeWordCap: "0"));
            service.FreeWordCap.Should().Be(EntitlementConstants.DefaultFreeWordCap);
        }

        // ---- IsPremiumAsync ----

        [Fact]
        public async Task IsPremiumAsync_NoRow_False()
        {
            SetupEntitlement(null);
            var service = CreateService();
            (await service.IsPremiumAsync(1)).Should().BeFalse();
        }

        [Fact]
        public async Task IsPremiumAsync_NullExpiry_False()
        {
            SetupEntitlement(new UserEntitlement { UserId = 1, PremiumExpiresAt = null });
            var service = CreateService();
            (await service.IsPremiumAsync(1)).Should().BeFalse();
        }

        [Fact]
        public async Task IsPremiumAsync_ExpiredInPast_False()
        {
            SetupEntitlement(new UserEntitlement { UserId = 1, PremiumExpiresAt = Now() - 60 });
            var service = CreateService();
            (await service.IsPremiumAsync(1)).Should().BeFalse();
        }

        [Fact]
        public async Task IsPremiumAsync_UnexpiredInFuture_True()
        {
            SetupEntitlement(new UserEntitlement { UserId = 1, PremiumExpiresAt = Now() + 3600 });
            var service = CreateService();
            (await service.IsPremiumAsync(1)).Should().BeTrue();
        }

        // ---- GetStatusAsync ----

        [Fact]
        public async Task GetStatusAsync_FreeUser_ReturnsFreePlanAndCounts()
        {
            SetupEntitlement(null);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(42);
            var service = CreateService(BuildConfig(freeWordCap: "500"));

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("free");
            status.PremiumPeriod.Should().BeNull();
            status.PremiumExpiresAt.Should().BeNull();
            status.SavedWordCount.Should().Be(42);
            status.WordCap.Should().Be(500);
        }

        [Fact]
        public async Task GetStatusAsync_PremiumUser_ReturnsPremiumPlanAndExpiry()
        {
            var expiry = Now() + 3600;
            SetupEntitlement(new UserEntitlement
            {
                UserId = 1,
                PremiumExpiresAt = expiry,
                ProductId = EntitlementConstants.AppleMonthlyProductId
            });
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(1000);
            var service = CreateService(BuildConfig(freeWordCap: "500"));

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("premium");
            status.PremiumPeriod.Should().Be(EntitlementConstants.MonthlyPremiumPeriod);
            status.PremiumExpiresAt.Should().Be(expiry);
            status.SavedWordCount.Should().Be(1000);
            status.WordCap.Should().Be(500);
        }

        [Fact]
        public async Task GetStatusAsync_YearlyPremiumUser_ReturnsYearlyPeriod()
        {
            var expiry = Now() + 3600;
            SetupEntitlement(new UserEntitlement
            {
                UserId = 1,
                PremiumExpiresAt = expiry,
                ProductId = EntitlementConstants.AppleYearlyProductId
            });
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(1000);
            var service = CreateService();

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("premium");
            status.PremiumPeriod.Should().Be(EntitlementConstants.YearlyPremiumPeriod);
        }

        [Fact]
        public async Task GetStatusAsync_ExpiredYearlySubscription_ReturnsNullPeriod()
        {
            SetupEntitlement(new UserEntitlement
            {
                UserId = 1,
                PremiumExpiresAt = Now() - 60,
                ProductId = EntitlementConstants.AppleYearlyProductId
            });
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(42);
            var service = CreateService();

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("free");
            status.PremiumPeriod.Should().BeNull();
        }

        [Fact]
        public async Task GetStatusAsync_ManualPremiumGrant_ReturnsNullPeriod()
        {
            SetupEntitlement(new UserEntitlement
            {
                UserId = 1,
                PremiumExpiresAt = Now() + 3600,
                ProductId = null
            });
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(42);
            var service = CreateService();

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("premium");
            status.PremiumPeriod.Should().BeNull();
        }

        [Fact]
        public async Task GetStatusAsync_UnknownProduct_ReturnsNullPeriod()
        {
            SetupEntitlement(new UserEntitlement
            {
                UserId = 1,
                PremiumExpiresAt = Now() + 3600,
                ProductId = "premium_lifetime"
            });
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(42);
            var service = CreateService();

            var status = await service.GetStatusAsync(1);

            status.Plan.Should().Be("premium");
            status.PremiumPeriod.Should().BeNull();
        }

        // ---- UpsertAsync ----

        [Fact]
        public async Task UpsertAsync_NoExistingRow_Inserts()
        {
            SetupEntitlement(null);
            UserEntitlement? inserted = null;
            _entitlementRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserEntitlement>()))
                .Callback<UserEntitlement>(e => inserted = e)
                .ReturnsAsync(true);
            var service = CreateService();

            var expiry = Now() + 3600;
            await service.UpsertAsync(
                1,
                expiry,
                "appstore",
                "txn-1",
                EntitlementConstants.AppleMonthlyProductId);

            inserted.Should().NotBeNull();
            inserted!.UserId.Should().Be(1);
            inserted.PremiumExpiresAt.Should().Be(expiry);
            inserted.Store.Should().Be("appstore");
            inserted.OriginalTransactionId.Should().Be("txn-1");
            inserted.ProductId.Should().Be(EntitlementConstants.AppleMonthlyProductId);
            inserted.CreatedAt.Should().BeGreaterThan(0);
            inserted.UpdatedAt.Should().Be(inserted.CreatedAt);
            _entitlementRepoMock.Verify(r => r.UpdateAsync(It.IsAny<UserEntitlement>()), Times.Never);
        }

        [Fact]
        public async Task UpsertAsync_ExistingRow_Updates()
        {
            var existing = new UserEntitlement
            {
                Id = 9, UserId = 1, PremiumExpiresAt = Now() - 10,
                Store = "old", OriginalTransactionId = "old-txn",
                CreatedAt = 111, UpdatedAt = 111
            };
            SetupEntitlement(existing);
            _entitlementRepoMock.Setup(r => r.UpdateAsync(It.IsAny<UserEntitlement>())).ReturnsAsync(true);
            var service = CreateService();

            var expiry = Now() + 7200;
            await service.UpsertAsync(1, expiry, "playstore", "txn-2", "play_product");

            existing.PremiumExpiresAt.Should().Be(expiry);
            existing.Store.Should().Be("playstore");
            existing.OriginalTransactionId.Should().Be("txn-2");
            existing.ProductId.Should().Be("play_product");
            existing.UpdatedAt.Should().BeGreaterThan(111);
            _entitlementRepoMock.Verify(r => r.UpdateAsync(existing), Times.Once);
            _entitlementRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserEntitlement>()), Times.Never);
        }

        [Fact]
        public async Task UpsertAsync_ExistingLaterExpiry_LeavesTheRowUnchanged()
        {
            var laterExpiry = Now() + 7200;
            var existing = new UserEntitlement
            {
                Id = 9,
                UserId = 1,
                PremiumExpiresAt = laterExpiry,
                Store = "manual",
                OriginalTransactionId = null,
                ProductId = EntitlementConstants.AppleYearlyProductId,
                CreatedAt = 111,
                UpdatedAt = 222
            };
            SetupEntitlement(existing);
            var service = CreateService();

            await service.UpsertAsync(
                1,
                laterExpiry - 1,
                "appstore",
                "txn-old",
                EntitlementConstants.AppleMonthlyProductId);

            existing.PremiumExpiresAt.Should().Be(laterExpiry);
            existing.Store.Should().Be("manual");
            existing.OriginalTransactionId.Should().BeNull();
            existing.ProductId.Should().Be(EntitlementConstants.AppleYearlyProductId);
            existing.UpdatedAt.Should().Be(222);
            _entitlementRepoMock.Verify(r => r.UpdateAsync(It.IsAny<UserEntitlement>()), Times.Never);
        }

        [Fact]
        public async Task UpsertAsync_ExistingExpiry_ExtendsOnlyWithLaterReceipt()
        {
            var existing = new UserEntitlement
            {
                Id = 9,
                UserId = 1,
                PremiumExpiresAt = Now() + 3600,
                Store = "appstore",
                OriginalTransactionId = "txn-1",
                ProductId = EntitlementConstants.AppleMonthlyProductId,
                CreatedAt = 111,
                UpdatedAt = 111
            };
            SetupEntitlement(existing);
            _entitlementRepoMock.Setup(r => r.UpdateAsync(existing)).ReturnsAsync(true);
            var service = CreateService();
            var laterExpiry = Now() + 7200;

            await service.UpsertAsync(
                1,
                laterExpiry,
                "appstore",
                "txn-1",
                EntitlementConstants.AppleYearlyProductId);

            existing.PremiumExpiresAt.Should().Be(laterExpiry);
            existing.Store.Should().Be("appstore");
            existing.OriginalTransactionId.Should().Be("txn-1");
            existing.ProductId.Should().Be(EntitlementConstants.AppleYearlyProductId);
            _entitlementRepoMock.Verify(r => r.UpdateAsync(existing), Times.Once);
        }
    }
}
