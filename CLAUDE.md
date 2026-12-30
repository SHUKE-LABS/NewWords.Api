# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

NewWords.Api is a multilingual vocabulary learning application that helps users build and manage their foreign language vocabulary. The application supports multiple languages and uses AI-powered explanations to help users understand new words in context.

## Architecture

This is a .NET 8 Web API solution with a clean architecture pattern:

### Project Structure
- **NewWords.Api** - Main Web API project containing controllers, entities, services, and DTOs
- **Api.Framework** - Shared framework library providing base classes, helpers, and common functionality
- **LLM** - Language Learning Model service for AI-powered word explanations and language detection

### Key Components
- **Entity Framework**: Uses SqlSugar ORM for database operations with MySQL
- **Authentication**: JWT Bearer token authentication; each token's user must still exist and its session must not have ended, otherwise `[Authorize]` endpoints return 401 (`JwtAuthenticationExtensions`; see "JWT sessions")
- **LLM Integration**: Multi-provider AI service using OpenAI first and OpenRouter fallback for explanations, stories, and language detection
- **Language Support**: 25+ supported languages for vocabulary learning
- **Repository Pattern**: Generic repository base classes for data access
- **Logging**: NLog with Seq integration for centralized structured logging

### Core Services
- **VocabularyService**: Manages user words, explanations, and vocabulary operations
- **ReviewService**: Review loop on `UserWords`: a fixed 6-level ladder, a due queue capped at 20 a day (`GET /Vocabulary/Review/Due`) and one `again`/`got_it` grade per word per user-local day (`POST /Vocabulary/Review/Grade`)
- **LanguageService**: Handles AI-powered word explanations and language detection using configurable agents
- **AuthService**: JWT authentication and user management
- **PasswordResetService**: Emailed single-use reset links and the page behind them (`/Account/RequestPasswordReset`, `/Account/ResetPassword`)
- **AccountService**: Language preferences, signing out everywhere, and the first password of a Google- or Apple-only account (`POST /Account/SetPassword`, confirmed by a linked ID token; error `40301` when it is not confirmed, `40902` when a password exists)
- **ConfigurationService**: Manages LLM agent configurations and provider settings

## Development Commands

### Build and Run
```bash
# Build the entire solution
dotnet build NewWords.Api.sln

# Run the API in development mode
dotnet run --project src/NewWords.Api

# Run with specific profile
dotnet run --project src/NewWords.Api --launch-profile https
```

### Database
- Uses SqlSugar ORM with MySQL
- Connection configuration in `appsettings.json` under `DatabaseConnectionOptions`
- Database migrations are ordered, idempotent SQL scripts in `migration_scripts/` (`NN_<name>.sql`)
- **Applied automatically on deploy** (issue #41): `migration_scripts/apply_migrations.sh` runs on the VPS during `deploy_to_production.yml`, against the new release directory while the previous version still serves, tracked by a `schema_migrations` ledger so each script runs exactly once. A migration failure fails the deploy before restart. Add a migration by dropping the next-numbered idempotent `NN_*.sql`; see `migration_scripts/README.md` (including the one-time baseline precondition for the first automated deploy).
- **Schema changes must work with the previous release**: it serves while migrations run and again after a rollback. Add only; drop or rename a column or table once no kept release uses it. See `documents/production-deployment.md`.

### Deploying to production (issue #46)
Production deploy is **manually gated**, not push-triggered. A merge to `master` runs the `test` job in `.github/workflows/deploy_to_production.yml` (build + tests) but does **not** touch prod. To ship, run that workflow by hand: GitHub → **Actions** → *Deploy NewWords.Api to production* → **Run workflow** (`workflow_dispatch`). Only that manual run executes `build-and-deploy`, which copies the build into a new release directory, applies pending DB migrations, switches the `current` symlink, restarts the systemd service and checks `/health` and its commit; a failed check restores the previous release. This decouples "code merged" from "users disrupted" so releases land at a deliberate time.

The host keeps previous releases. *Roll back production* goes back to one in seconds, without a build or a migration: `documents/production-deployment.md`.

### Development URLs
- HTTP: http://localhost:5116
- HTTPS: https://localhost:7162
- Swagger UI available at `/swagger` endpoint

### Launch Profiles
- **http**: Standard development profile (localhost only)
- **https**: HTTPS development profile
- **Local**: Local development profile (binds to all interfaces: `http://*:5116`)

## Configuration

### Key Configuration Sections
- **DatabaseConnectionOptions**: MySQL connection settings
- **Jwt**: JWT authentication configuration  
- **Agents**: LLM provider configurations (OpenAI primary, OpenRouter fallback)
- **ExplanationRewrite**: Background rewrite of old explanations with the first explanation model; off by default, read live (settings are documented in `appsettings.json`)
- **Vocabulary:LookupRateLimitPerHour** / **Vocabulary:AddGenerationRateLimitPerHour** / **Stories:GenerationRateLimitPerHour**: Per-user hourly limits on word lookups (default 60, error `42903`), added words that need a model call (default 60, error `42905`) and manual story generation (default 10, error `42904`), read live; adding a word that already has an explanation and the daily story job are not limited
- **Auth:FailedLoginLimitPerHour**: Failed password logins allowed per account per rolling hour (default 10, error `42906`), read live; past the limit the password is not checked, a successful login clears the count, and Google and Apple sign-in are not limited
- **Auth:PasswordResetRequestLimitPerHour**: Password-reset mails per account per rolling hour (default 3), read live; past the limit the answer stays the same and no mail is sent
- **SupportedLanguages**: Array of supported language codes and names
- **AllowedCorsOrigins**: CORS configuration for frontend integration
- **AppStore**: Apple App Store Server API credentials for receipt verification (see below)
- **GooglePlay**: Google Play purchase verification credentials and product IDs (see below)
- **AppleSignIn**: Sign in with Apple identity-token and token-endpoint credentials (see below)
- **Redis**: Redis-backed dynamic configuration source (see below)

### Redis-Backed Dynamic Configuration
The `Redis` section wires the [ConfigManager.Provider](https://www.nuget.org/packages/ConfigManager.Provider) as an `IConfiguration` source, so LLM agent/model config can be adjusted through [ConfigManager.Web](https://github.com/shukebeta/ConfigManager.Web) without editing `appsettings.json` or redeploying.

- **Settings**: `ConnectionString` (StackExchange.Redis format), `Database` (index, default `0`), `ProjectPrefix` (`newwords.api`).
- **Registered last** in `Program.cs`, so values in Redis take authority over `appsettings.json`, environment variables, and command-line args.
- **Optional**: the source is only added when the connection string and prefix are set and the connection string is not the unsubstituted `PRODUCTION_REDIS_CONNECTION` placeholder. If Redis is unreachable, the app degrades gracefully and boots from `appsettings.json`.
- **Key format**: `newwords.api:<config-path>`. The provider strips the `newwords.api:` prefix and exposes the rest as a flat `IConfiguration` key (no JSON parsing), so arrays use the standard .NET indexed form. Examples:
  - `newwords.api:Agents:0:Provider` → `openai`
  - `newwords.api:Agents:0:BaseUrl` → `https://api.openai.com/v1`
  - `newwords.api:Agents:0:ApiKey` → `<openai-key>` (the real OpenAI key)
  - `newwords.api:Agents:0:Models:0` → `gpt-6-luna`
  - `newwords.api:Agents:1:Provider` → `openrouter`
  - `newwords.api:Agents:1:BaseUrl` → `https://openrouter.ai/api/v1`
  - `newwords.api:Agents:1:ApiKey` → `<openrouter-key>` (the real OpenRouter key)
  - `newwords.api:Agents:1:Models:0` → `openai/gpt-6-luna`
  - `newwords.api:Agents:1:Models:1` → `openai/gpt-5.6-luna`
  - `newwords.api:Explanation:PreferredModels:0` → `gpt-6-luna`
  - `newwords.api:Explanation:PreferredModels:1` → `openai/gpt-6-luna`
  - `newwords.api:Explanation:PreferredModels:2` → `openai/gpt-5.6-luna`
  - The active rollout uses exactly `Agents:0` for OpenAI, `Agents:1` for OpenRouter with `Models:0..1`, and `Explanation:PreferredModels:0..2`. Before Redis becomes authoritative, remove stale `newwords.api:Agents:0:*` OpenRouter keys, old `Agents:0:Models:1` model values, any `Agents:1:*` leftovers, and stale preferred-model indexes above `:2`.
- API keys live in Redis (an internal-only service; operator key visibility is accepted). Auth on the ConfigManager.Web edit path is a deployment concern (internal-only bind / reverse-proxy auth), not app code.
- No-restart reload of these values pairs with issue #20; the provider's pub/sub reload is in place, but cached config consumers are refreshed there.

#### Rollout checklist (before flipping `PRODUCTION_REDIS_CONNECTION` to a real value)

Once `PRODUCTION_REDIS_CONNECTION` is substituted to a real connection string, Redis is registered last and becomes authoritative for `Agents:*` and `Explanation:PreferredModels:*` (last-registered-wins). If those keys aren't fully populated in ConfigManager.Web at that moment (e.g. `Provider` set but `ApiKey` missing/empty), the Production fail-fast in `Program.cs` (`AgentApiKeyValidator`, issue #6) throws on every restart and the service crash-loops. Follow this order so the switch is verified locally first:

Set both GitHub deploy secrets `OPENAI_API_KEY` and `XAI_API_KEY` before the manual production deploy. The workflow substitutes them into the two shipped agents; an unset secret leaves an empty key and the production fail-fast stops the deploy.

1. **Populate every required key in ConfigManager.Web** for the `newwords.api` prefix before touching the production secret:
   - `newwords.api:Agents:0:Provider`, `:BaseUrl`, `:ApiKey` (`<openai-key>`), `:Models:0` (`gpt-6-luna`)
   - `newwords.api:Agents:1:Provider`, `:BaseUrl`, `:ApiKey` (`<openrouter-key>`), `:Models:0..1` (`openai/gpt-6-luna`, then `openai/gpt-5.6-luna`)
   - `newwords.api:Explanation:PreferredModels:0..2` (`gpt-6-luna`, `openai/gpt-6-luna`, `openai/gpt-5.6-luna`)
   - Remove stale keys above those indexes and old `Agents:0` OpenRouter values before enabling the Redis override.
2. **Verify locally against the same Redis instance/prefix.** Point `appsettings.Local.json`'s `Redis` section (`ConnectionString`, `Database`, `ProjectPrefix`) at the same instance, run the API, and confirm:
   - startup logs show no `AgentApiKeyValidator` issues, and
   - a real explanation request succeeds end-to-end.
3. **Only then set/change `PRODUCTION_REDIS_CONNECTION`** in the production secret.
4. **Watch the deploy.** The deploy workflow's post-restart health gate (`.github/workflows/deploy_to_production.yml`) fails the run if the service crash-loops; also watch Seq for a few minutes for late errors.

### Apple App Store Receipt Verification (issue #38)
Clients submit a StoreKit 2 transaction id to `POST /Entitlement/VerifyApple`; the backend fetches the authoritative signed transaction from the **App Store Server API** (via `Mimo.AppStoreServerLibrary`), validates its JWS signature against Apple's certificate chain (`Certificates/AppleRootCA-G3.cer`), and on a valid active subscription upserts the #37 entitlement (`store = "appstore"`, `PremiumExpiresAt`, `OriginalTransactionId`). Restore reuses the same endpoint. Invalid / expired / tampered / revoked transactions grant nothing and return error code `42902` (`AppleVerificationFailedErrorCode`).

- **`AppStore` config section**: `BundleId`, `KeyId`, `IssuerId`, `PrivateKey`, `Environment`.
  - `PrivateKey` is the ES256 `.p8` key as **raw PEM** (convenient for Redis/Local) or **base64-encoded PEM** (single-line, deploy-secret friendly since a multiline PEM does not `sed`-substitute into JSON cleanly).
  - `Environment`: `"Production"`, `"Sandbox"`, or empty. **Empty** = query Production first and fall back to Sandbox on a TransactionIdNotFound (4040010) error or a Production HTTP 401 — the correct default for mixed live/sandbox transactions before the app is on sale. Pin `"Sandbox"` for sandbox-only testing to skip the Production round-trip.
- **Redis override keys**: `newwords.api:AppStore:BundleId`, `:KeyId`, `:IssuerId`, `:PrivateKey`, `:Environment` (re-read per verification call, so a change takes effect without restart).
- **Production channel**: the manually gated `deploy_to_production.yml` workflow keeps the bundle ID `com.shukebeta.newwords` in source and substitutes repository variables `PRODUCTION_APP_STORE_KEY_ID` and `PRODUCTION_APP_STORE_ISSUER_ID`, plus the base64 `.p8` repository secret `PRODUCTION_APP_STORE_PRIVATE_KEY_B64`. Missing values warn and leave placeholders in place; they do not fail startup.
- **Not validated at boot.** Unlike the LLM keys (`AgentApiKeyValidator`, issue #6), Apple creds are deliberately **not** fail-fast: iOS is not live yet, so a missing/placeholder key must not crash-loop the service. The endpoint returns error `42902` ("not configured") until real creds are set.
- **Sandbox coverage**: grant/reject logic and the Production→Sandbox fallback are covered by mocked-verifier tests plus stub-handler tests through the real Mimo client; the tests use a deterministic signed fixture, while a real Apple sandbox verification still requires live credentials and remains a manual step (not run in CI).
- **Follow-ups (out of scope here)**: App Store Server Notifications V2 webhook (for server-side renewal/refund tracking).

### Google Play Purchase Verification (issue #150)
Clients submit a Play Billing purchase token to `POST /Entitlement/VerifyGoogle`; the backend reads it with `purchases.subscriptionsv2.get` and, for an active subscription to an allowed product, upserts the entitlement (`store = "playstore"`). Restore reuses the same endpoint. Every other result grants nothing and returns error code `42907` (`GoogleVerificationFailedErrorCode`). The client acknowledges the purchase after the server accepts it.

- **`GooglePlay` config section** (read per call, not validated at boot; the endpoint returns `42907` while a value is empty or a placeholder): `PackageName`, `ServiceAccountJsonB64` (base64 of the service-account JSON key) and `AllowedProductIds` (comma-separated).
- **Redis override keys**: `newwords.api:GooglePlay:PackageName`, `:ServiceAccountJsonB64`, `:AllowedProductIds`.
- **Production channel**: `deploy_to_production.yml` keeps the package name `com.shukebeta.newwords` in source and substitutes the repository variable `PRODUCTION_GOOGLE_PLAY_ALLOWED_PRODUCT_IDS` and the repository secret `PRODUCTION_GOOGLE_PLAY_SERVICE_ACCOUNT_B64`. Missing values warn and leave placeholders in place.
- **Ownership**: a purchase belongs to the first account that verifies it, as for the App Store. `OriginalTransactionId` holds the SHA-256 of the token, because tokens are case-sensitive and may not fit the column. A token linked to an earlier one (plan change, resubscription) must have the same owner.
- **Earlier expiry**: a plan change can end earlier than the plan it replaces. The row is overwritten if it holds the same purchase or the linked one; any other row changes only for a later expiry.
- **Not covered**: real-time developer notifications (renewals and refunds).

### Sign in with Apple (issue #65)

`POST /Auth/AppleLogin` validates the Apple identity token against Apple's JWKS and the native
bundle ID `com.shukebeta.newwords`. The optional authorization code is exchanged for a refresh
token, which is stored on `UserExternalLogin` and revoked when the account is deleted. Private
relay addresses never link an existing account by email, but create a new account on first use.

- **`AppleSignIn` config**: `ClientId`, `TeamId`, `KeyId`, and `PrivateKeyB64`. `PrivateKeyB64` is
  base64-encoded PEM for the Sign in with Apple `.p8` key and is never committed as a real value.
- **Production channel**: the manually gated `deploy_to_production.yml` workflow substitutes
  `PRODUCTION_APPLE_SIGN_IN_CLIENT_ID`, `_TEAM_ID`, and `_KEY_ID` repository variables plus the
  `PRODUCTION_APPLE_SIGN_IN_PRIVATE_KEY_B64` repository secret into `appsettings.json`. Missing
  values warn and keep placeholders; they do not fail startup.
- **Redis override keys**: `newwords.api:AppleSignIn:ClientId`, `:TeamId`, `:KeyId`, and
  `:PrivateKeyB64`. Redis is registered last and shadows the substituted appsettings values.
- **Apple Developer setup**: enable Sign in with Apple on App ID `com.shukebeta.newwords` and
  create the key. A Services ID is not needed for the native flow; it is a future web-flow step.
- **Deletion**: Password-backed accounts must re-enter their password; Google- or Apple-only
  accounts use the current JWT session without a second provider sign-in. Legacy `idToken` fields
  are ignored. Apple refresh-token revocation failures are logged and never block local account
  deletion.

### JWT sessions (issue #144)

- Every user JWT carries the `session_version` claim (`SessionClaims`). `[Authorize]` endpoints
  return 401 when it differs from `Users.SessionVersion`. A JWT without the claim counts as version 0.
- Raising `Users.SessionVersion` by one ends all sessions of that user. A password reset and
  `POST /account/signOutEverywhere` do this; the latter also ends the session that calls it.
- Build the claims of any new kind of user JWT with `SessionClaims.Create`, or it stops working once
  the user's version is above 0.
- `POST /account/refreshToken` returns a new JWT with the normal lifetime in `data.token`, so an active
  session does not expire. It copies the user id, email and version from the presented JWT
  (`SessionClaims.Renew`) and never reads the current version: a refresh that runs during a password
  reset must not turn an ended session into a valid one. The presented JWT stays valid.
- Update only the `Users` columns you change. Writing a whole row that was read earlier can restore
  the old password and version.

### Free-word cap policy for legacy accounts (issue #47)
The 500-word free cap applies uniformly to every non-premium account, including accounts created
before issue #37. Existing words remain in place, but genuinely new adds by a non-premium account
at the cap return `42901`. The policy has no legacy backfill and no separate cap-exemption state.

User 1's existing over-cap account is the explicit operational exception: its manual premium grant
must remain durable/long-term in the existing server-side entitlement model. Reopen the
grandfathering question if a future bulk import reintroduces pre-cap accounts.

### Environment-Specific Settings
- Development settings in `appsettings.Development.json`
- Local development settings in `appsettings.Local.json` (git-ignored)
- Production secrets should be replaced in `appsettings.json` by the deploy workflow (placeholders:
  `PRODUCTION_MYSQL_PASSWORD`, `PRODUCTION_SYMMETRIC_SECURITY_KEY`, `PRODUCTION_REDIS_CONNECTION`,
  `OPENAI_API_KEY`, `XAI_API_KEY`, `seq-api-key-placeholder` from `PRODUCTION_SEQ_API_KEY`, and the Apple `AppStore`
  keys). Sign in with Apple values use the `PRODUCTION_APPLE_SIGN_IN_*` variables/secret described
  above; do not commit the `.p8` private key.

## LLM Integration

The application uses a flexible agent-based system for AI services:
- Multiple providers supported with fallback mechanisms
- Configurable model selection per provider
- Language-specific prompts for word explanations
- Supports both free and paid model tiers

## Database Schema

Key entities:
- **Users**: User accounts and profiles
- **UserWords**: User's vocabulary progress tracking
- **WordExplanations**: AI-generated word explanations
- **WordCollections**: Predefined vocabulary sets (CET-4/6, GRE, TOEFL, etc.)
- **UserStoryProgress**: Per user and learning language, the time up to which added words have been used for stories
- **WordLookupForm**: Looked-up forms the model corrected, mapped to the canonical word per language pair
- **QueryHistory**: Track user interaction history
- **UserSettings**: Per-user configuration and preferences

## API Structure

Controllers follow RESTful patterns:
- **AuthController**: Login, registration, token management
- **VocabularyController**: Word management and explanations; `RefreshExplanation` returns error `40901` when every configured model has already explained the word
- **UserController**: User profile management
- **SettingsController**: User preferences
- **StoriesController**: Story lists, favorites, and manual story generation

All controllers inherit from `BaseController` which provides common functionality and user context access.

## Logging Configuration

The application uses NLog with Seq integration for centralized logging:

### NLog Setup
- **File Logging**: Local log files in `logs/` directory
- **Console Logging**: Development console output
- **Seq Logging**: Centralized structured logging to Seq server
- **Asynchronous targets**: requests only queue their log lines, so a slow Seq does not delay them. Each target queues up to 10,000 lines and drops new ones when full. The queues are flushed when the host stops, which takes up to 15 s while Seq hangs

### Structured Logging Properties
- **Environment**: Automatically detects from `ASPNETCORE_ENVIRONMENT`
- **Host**: Machine hostname for environment identification
- **Application**: Set to "NewWords.Api"
- **Version**: Application version from configuration

### Log Filtering
ASP.NET Core framework verbose logs are filtered to reduce noise:
- Execution logs (`Microsoft.AspNetCore.Mvc.Infrastructure.*`)
- Routing logs (`Microsoft.AspNetCore.Routing.*`)
- Authorization logs (`Microsoft.AspNetCore.Authorization.*`)
- Hosting logs (`Microsoft.AspNetCore.Hosting.*`)

Only Warning level and above are logged for these categories, while application logs remain at Information level.

### Running with Logging
```bash
# Run with Local profile (recommended for development)
dotnet run --launch-profile Local

# Run with Development profile
dotnet run --launch-profile http
```

## Build & Test Commands
- Build solution: `dotnet build`
- Run application: `dotnet run --project src/NewWords.Api`
- Run with Local environment: `dotnet run --project src/NewWords.Api --launch-profile Local`
