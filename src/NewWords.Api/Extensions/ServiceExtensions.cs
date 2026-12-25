using Api.Framework;
using LLM;
using LLM.Services;
using NewWords.Api.Helpers;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.AppleAppStore;
using NewWords.Api.Services.GooglePlay;
using NewWords.Api.Services.interfaces;

namespace NewWords.Api.Extensions;

public static class ServiceExtensions
{
    public static void RegisterServices(this IServiceCollection services)
    {
        // Register Application Services
        services.AddSingleton(typeof(IRepositoryBase<>), typeof(RepositoryBase<>));
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<ILanguageService, LanguageService>();
        services.AddSingleton<IQueryHistoryService, QueryHistoryService>();
        services.AddSingleton<IUserWordRepository, UserWordRepository>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<IUserService, UserService>();
        services.AddSingleton<IAccountService, AccountService>();
        services.AddSingleton<IPasswordVerificationService, PasswordVerificationService>();
        services.AddSingleton<IGoogleIdTokenVerifier, GoogleIdTokenVerifier>();
        services.AddSingleton<IGoogleAuthService, GoogleAuthService>();
        services.AddMemoryCache();
        services.AddHttpClient();
        services.AddSingleton<IAppleIdTokenVerifier, AppleIdTokenVerifier>();
        services.AddSingleton<IAppleSignInClient, AppleSignInClient>();
        services.AddSingleton<IAppleAuthService, AppleAuthService>();
        services.AddSingleton<IStoryRepository, StoryRepository>();
        services.AddSingleton<IAccountDeletionService, AccountDeletionService>();
        services.AddSingleton<IExternalLoginTokenRevocationHook, AppleExternalLoginTokenRevocationHook>();
        services.AddHttpClient<IEmailSender, ResendEmailSender>();
        services.AddScoped<IEmailVerificationService, EmailVerificationService>();
        services.AddScoped<IPasswordResetService, PasswordResetService>();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddSingleton<IEntitlementService, EntitlementService>();
        services.AddSingleton<IStorePurchaseBindingRepository, StorePurchaseBindingRepository>();
        services.AddSingleton<IStorePurchaseBindingService, StorePurchaseBindingService>();
        services.AddTransient<AppStoreUnauthorizedResponseHandler>();
        services.AddHttpClient(AppStoreTransactionClient.HttpClientName)
            .AddHttpMessageHandler<AppStoreUnauthorizedResponseHandler>();
        services.AddSingleton<IAppStoreTransactionClient, AppStoreTransactionClient>();
        services.AddSingleton<IAppleTransactionVerifier, AppleTransactionVerifier>();
        services.AddSingleton<IAppStoreService, AppStoreService>();
        services.AddSingleton<IGooglePlaySubscriptionClient, GooglePlaySubscriptionClient>();
        services.AddSingleton<IGooglePlayService, GooglePlayService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IWordLookupRateLimiter, WordLookupRateLimiter>();
        services.AddSingleton<IWordAddRateLimiter, WordAddRateLimiter>();
        services.AddSingleton<IStoryGenerationRateLimiter, StoryGenerationRateLimiter>();
        services.AddSingleton<IFailedLoginRateLimiter, FailedLoginRateLimiter>();
        services.AddSingleton<IPasswordResetRateLimiter, PasswordResetRateLimiter>();
        services.AddSingleton<IVocabularyService, VocabularyService>();
        services.AddSingleton<IReviewService, ReviewService>();
        services.AddSingleton<IStoryService, StoryService>();
        services.AddHostedService<StoryGenerationBackgroundService>();
        services.AddHostedService<ExplanationRewriteBackgroundService>();
    }
}
