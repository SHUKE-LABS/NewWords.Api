using Api.Framework;
using FluentAssertions;
using Google;
using Google.Apis.AndroidPublisher.v3.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Constants;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models;
using NewWords.Api.Models.DTOs.Entitlement;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.GooglePlay;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

/// <summary>
/// Runs the service with a fake Google client and the real ownership and entitlement services on
/// a SQLite file, so "nothing changed" is checked on the stored rows.
/// </summary>
public sealed class GooglePlayServiceTests : IDisposable
{
    private const int UserId = 1;
    private const int OtherUserId = 2;
    private const string Token = "token-Abc.123";
    private const string PackageName = "com.example.app";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"newwords-googleplay-{Guid.NewGuid():N}.db");
    private readonly SqlSugarClient _db;
    private readonly FakeGoogleClient _client = new();
    private readonly DateTimeOffset _expiry = DateTimeOffset.FromUnixTimeSeconds(
        DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds());

    public GooglePlayServiceTests()
    {
        _db = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = $"DataSource={_path}",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = false
        });
        _db.Ado.ExecuteCommand("""
            CREATE TABLE UserEntitlements (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                UserId INTEGER NOT NULL UNIQUE,
                PremiumExpiresAt INTEGER,
                Store TEXT,
                OriginalTransactionId TEXT,
                ProductId TEXT,
                CreatedAt INTEGER NOT NULL,
                UpdatedAt INTEGER NOT NULL
            );
            CREATE TABLE StorePurchaseBinding (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Store TEXT NOT NULL,
                OriginalTransactionId TEXT NOT NULL,
                UserId INTEGER NOT NULL,
                CreatedAt INTEGER NOT NULL,
                UNIQUE (Store, OriginalTransactionId)
            );
            """);
    }

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_path);
    }

    [Theory]
    [InlineData("premium_monthly", "monthly")]
    [InlineData("premium_yearly", "yearly")]
    public async Task ActiveAllowedSubscription_GrantsPremiumUntilItsExpiry(string productId, string period)
    {
        _client.Purchases[Token] = Purchase(Item(productId, _expiry));

        var status = await VerifyAsync();

        status.Plan.Should().Be("premium");
        status.PremiumPeriod.Should().Be(period);
        status.PremiumExpiresAt.Should().Be(_expiry.ToUnixTimeSeconds());
        _client.RequestedPackage.Should().Be(PackageName);
        var row = Entitlements().Should().ContainSingle().Subject;
        row.UserId.Should().Be(UserId);
        row.Store.Should().Be("playstore");
        row.ProductId.Should().Be(productId);
        row.OriginalTransactionId.Should().Be(GooglePlayService.GetPurchaseId(Token));
    }

    [Fact]
    public async Task GracePeriodAndUserCanceled_StayPremiumUntilExpiry()
    {
        _client.Purchases["grace"] = Purchase(
            "SUBSCRIPTION_STATE_IN_GRACE_PERIOD", null, Item("premium_monthly", _expiry));
        _client.Purchases["canceled"] = Purchase(
            "SUBSCRIPTION_STATE_CANCELED",
            new CanceledStateContext { UserInitiatedCancellation = new UserInitiatedCancellation() },
            Item("premium_monthly", _expiry));

        (await VerifyAsync(token: "grace")).Plan.Should().Be("premium");
        (await VerifyAsync(OtherUserId, "canceled")).Plan.Should().Be("premium");
    }

    [Fact]
    public async Task PendingPlanChange_UsesTheAllowedItemThatExpiresLast()
    {
        _client.Purchases[Token] = Purchase(
            Item("premium_monthly", _expiry),
            Item("premium_yearly", _expiry.AddDays(300)),
            Item("other_product", _expiry.AddDays(900)),
            new SubscriptionPurchaseLineItem { ProductId = "premium_yearly" });

        var status = await VerifyAsync();

        status.PremiumPeriod.Should().Be("yearly");
        status.PremiumExpiresAt.Should().Be(_expiry.AddDays(300).ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData("SUBSCRIPTION_STATE_PENDING")]
    [InlineData("SUBSCRIPTION_STATE_EXPIRED")]
    [InlineData("SUBSCRIPTION_STATE_ON_HOLD")]
    [InlineData("SUBSCRIPTION_STATE_PAUSED")]
    [InlineData("SUBSCRIPTION_STATE_CANCELED")]
    [InlineData(null)]
    public async Task StateThatDoesNotEntitle_ChangesNothing(string? state)
    {
        _client.Purchases[Token] = Purchase(state, null, Item("premium_monthly", _expiry));

        await AssertRejectedWithoutChangesAsync();
    }

    [Fact]
    public async Task CancellationByTheSystem_ChangesNothing()
    {
        _client.Purchases[Token] = Purchase(
            "SUBSCRIPTION_STATE_CANCELED",
            new CanceledStateContext { SystemInitiatedCancellation = new SystemInitiatedCancellation() },
            Item("premium_monthly", _expiry));

        await AssertRejectedWithoutChangesAsync();
    }

    [Fact]
    public async Task PastExpiry_ChangesNothing()
    {
        _client.Purchases[Token] = Purchase(Item("premium_monthly", DateTimeOffset.UtcNow.AddSeconds(-1)));

        await AssertRejectedWithoutChangesAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tomorrow")]
    [InlineData("2999-01-01T00:00:00")]
    public async Task MissingOrMalformedExpiry_ChangesNothing(string? expiry)
    {
        _client.Purchases[Token] = Purchase(
            new SubscriptionPurchaseLineItem { ProductId = "premium_monthly", ExpiryTimeRaw = expiry });

        await AssertRejectedWithoutChangesAsync();
    }

    [Fact]
    public async Task ProductThatIsNotAllowed_ChangesNothing()
    {
        _client.Purchases[Token] = Purchase(Item("other_product", _expiry));

        await AssertRejectedWithoutChangesAsync();
    }

    [Fact]
    public async Task UnknownTokenOrAnotherPackage_ChangesNothing()
    {
        // Google answers both with an API error; the fake throws for a token it does not know.
        await AssertRejectedWithoutChangesAsync();

        _client.Calls.Should().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("../other")]
    [InlineData("token\n")]
    public async Task MalformedToken_IsRejectedWithoutCallingGoogle(string token)
    {
        await AssertRejectedWithoutChangesAsync(token);

        _client.Calls.Should().Be(0);
    }

    [Fact]
    public async Task TokenGrantedToAnotherAccount_IsRejectedLikeAnAppStoreTransaction()
    {
        _client.Purchases[Token] = Purchase(Item("premium_monthly", _expiry));
        await VerifyAsync();

        var act = () => VerifyAsync(OtherUserId);

        (await act.Should().ThrowAsync<BusinessException>())
            .Which.ErrorCode.Should().Be(EntitlementConstants.GoogleVerificationFailedErrorCode);
        Entitlements().Should().ContainSingle().Which.UserId.Should().Be(UserId);
        (await VerifyAsync()).Plan.Should().Be("premium", "the owner may restore");
    }

    [Fact]
    public async Task TokensThatDifferOnlyInCase_AreDifferentPurchases()
    {
        _client.Purchases["token-a"] = Purchase(Item("premium_monthly", _expiry));
        _client.Purchases["token-A"] = Purchase(Item("premium_monthly", _expiry));

        await VerifyAsync(UserId, "token-a");
        await VerifyAsync(OtherUserId, "token-A");

        Entitlements().Should().HaveCount(2);
    }

    [Fact]
    public async Task PlanChangeOfAnotherAccountsPurchase_IsRejectedAndBindsNothing()
    {
        _client.Purchases[Token] = Purchase(Item("premium_monthly", _expiry));
        var changed = Purchase(Item("premium_yearly", _expiry.AddDays(300)));
        changed.LinkedPurchaseToken = Token;
        _client.Purchases["changed"] = changed;
        await VerifyAsync();

        var act = () => VerifyAsync(OtherUserId, "changed");

        await act.Should().ThrowAsync<BusinessException>();
        _db.Queryable<StorePurchaseBinding>().ToList().Should().ContainSingle();
        (await VerifyAsync(token: "changed")).PremiumPeriod.Should().Be("yearly");
    }

    [Fact]
    public async Task PlanChangeWithAnEarlierExpiry_ReplacesTheOldPlan()
    {
        _client.Purchases[Token] = Purchase(Item("premium_monthly", _expiry));
        await VerifyAsync();
        var changed = Purchase(Item("premium_yearly", _expiry.AddDays(-1)));
        changed.LinkedPurchaseToken = Token;
        _client.Purchases["changed"] = changed;

        var status = await VerifyAsync(token: "changed");

        status.PremiumPeriod.Should().Be("yearly");
        status.PremiumExpiresAt.Should().Be(_expiry.AddDays(-1).ToUnixTimeSeconds());
        var row = Entitlements().Should().ContainSingle().Subject;
        row.ProductId.Should().Be("premium_yearly");
        row.OriginalTransactionId.Should().Be(GooglePlayService.GetPurchaseId("changed"));
        row.PremiumExpiresAt.Should().Be(_expiry.AddDays(-1).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task SamePurchaseWithAnEarlierExpiry_UpdatesTheRow()
    {
        _client.Purchases[Token] = Purchase(Item("premium_yearly", _expiry));
        await VerifyAsync();
        _client.Purchases[Token] = Purchase(Item("premium_monthly", _expiry.AddDays(-1)));

        await VerifyAsync();

        var row = Entitlements().Should().ContainSingle().Subject;
        row.ProductId.Should().Be("premium_monthly");
        row.PremiumExpiresAt.Should().Be(_expiry.AddDays(-1).ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData(null, null, null)] // manual grant
    [InlineData("appstore", Token, null)] // same purchase ID, other store
    [InlineData("playstore", "unlinked", null)]
    [InlineData("playstore", "unlinked", "")]
    [InlineData("playstore", "unlinked", "another")]
    public async Task OtherRowWithALaterExpiry_StaysUnchanged(string? store, string? storedToken, string? linkedToken)
    {
        var stored = StoreEntitlement(
            store, storedToken == null ? null : GooglePlayService.GetPurchaseId(storedToken));
        var purchase = Purchase(Item("premium_monthly", _expiry));
        purchase.LinkedPurchaseToken = linkedToken;
        _client.Purchases[Token] = purchase;

        await VerifyAsync();

        Entitlements().Should().ContainSingle().Which.Should().BeEquivalentTo(stored);
    }

    [Fact]
    public async Task RejectedVerification_LeavesTheStoredPurchaseUnchanged()
    {
        var stored = StoreEntitlement("playstore", GooglePlayService.GetPurchaseId(Token));
        _client.Purchases[Token] = Purchase(
            "SUBSCRIPTION_STATE_EXPIRED", null, Item("premium_monthly", _expiry));

        var act = () => VerifyAsync();

        await act.Should().ThrowAsync<BusinessException>();
        Entitlements().Should().ContainSingle().Which.Should().BeEquivalentTo(stored);
    }

    [Theory]
    [InlineData("GooglePlay:PackageName", "")]
    [InlineData("GooglePlay:ServiceAccountJsonB64", "")]
    [InlineData("GooglePlay:ServiceAccountJsonB64", "GOOGLE_PLAY_SERVICE_ACCOUNT_B64")]
    [InlineData("GooglePlay:AllowedProductIds", " , ")]
    [InlineData("GooglePlay:AllowedProductIds", "GOOGLE_PLAY_ALLOWED_PRODUCT_IDS")]
    public async Task UnsetSetting_IsNotConfigured(string key, string value)
    {
        var settings = Settings();
        settings[key] = value;

        await AssertNotConfiguredAsync(settings);
    }

    [Fact]
    public async Task NoGoogleSettings_IsNotConfigured()
    {
        await AssertNotConfiguredAsync([]);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("bm90IGpzb24=")] // "not json"
    [InlineData("eyJ0eXBlIjoiYXV0aG9yaXplZF91c2VyIiwiY2xpZW50X2lkIjoiYSIsImNsaWVudF9zZWNyZXQiOiJiIiwicmVmcmVzaF90b2tlbiI6ImMifQ==")] // an authorized_user credential
    public void CredentialThatIsNotAServiceAccountKey_IsRefused(string serviceAccountJsonB64)
    {
        var act = () => GooglePlaySubscriptionClient.CreateCredential(serviceAccountJsonB64);

        act.Should().Throw<Exception>();
    }

    private async Task AssertNotConfiguredAsync(Dictionary<string, string?> settings)
    {
        _client.Purchases[Token] = Purchase(Item("premium_monthly", _expiry));
        var act = () => CreateService(settings).VerifyAndGrantAsync(UserId, Token);

        var exception = (await act.Should().ThrowAsync<BusinessException>()).Which;
        exception.ErrorCode.Should().Be(42907);
        exception.Message.Should().Be("Google Play verification is not configured on the server.");
        _client.Calls.Should().Be(0);
        Entitlements().Should().BeEmpty();
    }

    private async Task AssertRejectedWithoutChangesAsync(string token = Token)
    {
        var act = () => VerifyAsync(token: token);

        (await act.Should().ThrowAsync<BusinessException>())
            .Which.ErrorCode.Should().Be(EntitlementConstants.GoogleVerificationFailedErrorCode);
        Entitlements().Should().BeEmpty();
        _db.Queryable<StorePurchaseBinding>().ToList().Should().BeEmpty();
    }

    private Task<EntitlementStatusDto> VerifyAsync(int userId = UserId, string token = Token)
        => CreateService(Settings()).VerifyAndGrantAsync(userId, token);

    private UserEntitlement StoreEntitlement(string? store, string? purchaseId)
    {
        _db.Insertable(new UserEntitlement
        {
            UserId = UserId,
            PremiumExpiresAt = _expiry.AddDays(300).ToUnixTimeSeconds(),
            Store = store,
            OriginalTransactionId = purchaseId,
            ProductId = "premium_yearly",
            CreatedAt = 111,
            UpdatedAt = 222
        }).ExecuteCommand();
        return Entitlements().Single();
    }

    private List<UserEntitlement> Entitlements() => _db.Queryable<UserEntitlement>().ToList();

    private GooglePlayService CreateService(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new GooglePlayService(
            _client,
            new EntitlementService(
                new RepositoryBase<UserEntitlement>(_db), Mock.Of<IUserWordRepository>(), configuration),
            new StorePurchaseBindingService(new StorePurchaseBindingRepository(
                _db, TimeProvider.System, NullLogger<StorePurchaseBindingRepository>.Instance)),
            configuration,
            TimeProvider.System,
            NullLogger<GooglePlayService>.Instance);
    }

    private static Dictionary<string, string?> Settings() => new()
    {
        ["GooglePlay:PackageName"] = PackageName,
        ["GooglePlay:ServiceAccountJsonB64"] = "e30=",
        ["GooglePlay:AllowedProductIds"] = "premium_monthly, premium_yearly"
    };

    private static SubscriptionPurchaseLineItem Item(string productId, DateTimeOffset expiry) => new()
    {
        ProductId = productId,
        ExpiryTimeRaw = expiry.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'")
    };

    private static SubscriptionPurchaseV2 Purchase(params SubscriptionPurchaseLineItem[] items)
        => Purchase("SUBSCRIPTION_STATE_ACTIVE", null, items);

    private static SubscriptionPurchaseV2 Purchase(
        string? state, CanceledStateContext? canceled, params SubscriptionPurchaseLineItem[] items) => new()
    {
        SubscriptionState = state,
        CanceledStateContext = canceled,
        LineItems = items
    };

    private sealed class FakeGoogleClient : IGooglePlaySubscriptionClient
    {
        public Dictionary<string, SubscriptionPurchaseV2> Purchases { get; } = new(StringComparer.Ordinal);
        public int Calls { get; private set; }
        public string? RequestedPackage { get; private set; }

        public Task<SubscriptionPurchaseV2> GetSubscriptionAsync(GooglePlayConfig config, string purchaseToken)
        {
            Calls++;
            RequestedPackage = config.PackageName;
            return Purchases.TryGetValue(purchaseToken, out var purchase)
                ? Task.FromResult(purchase)
                : throw new GoogleApiException("androidpublisher", "The purchase token was not found.");
        }
    }
}
