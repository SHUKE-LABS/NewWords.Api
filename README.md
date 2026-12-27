# NewWords.Api

An application that helps people learn new words in foreign languages
你的词汇教练

## Local Development

For local development setup with Docker Compose (MySQL, Redis, Seq), see [README.development.md](README.development.md).

这是一个帮你更快掌握一门外语的一个App：它记录你的生词，帮助你记住它的拼写、发音，以及更重要的，用法。

你不需要一个长长的生词表。你应该尽量把新加入的生词在一个月内把它从生词表里挪走，也就是说牢固的记住它，它对你不再是一个生词。

所以这个app有三个列表

生词表
半生不熟的单词表
熟词表


这个app要先问你的母语并保存你的母语。
这个app要问你正在学习哪个语言，新加入的生词就会保存到这个语言的生词表里。

## Subscription & Free Word Cap

Subscription entitlement is enforced server-side; client-reported purchase state is never
trusted (issue #37). A user is **premium** iff their `UserEntitlements.PremiumExpiresAt` is
non-null and still in the future; otherwise they are **free**.

- **Free plan cap:** a free user may keep up to `Subscription:FreeWordCap` saved words
  (default `500`). The cap is read from config (Redis/ConfigManager or `appsettings.json`) on
  every check, so it can be changed **without a redeploy**.
- **Enforcement:** `POST /Vocabulary/Add` blocks a free user at the cap **before any LLM call**
  when the add would create a genuinely new saved word — including a word already cached by
  other users. The block returns the distinct business error code `42901`
  (`EntitlementConstants.FreeWordCapReachedErrorCode`) so the client can show a paywall rather
  than a generic failure. Re-adding a word you already own is never blocked. Premium users have
  no cap.
- **Legacy accounts:** the cap applies uniformly to every non-premium account, including
  accounts created before issue #37. Existing words are retained, but a non-premium account at
  the cap is blocked from genuinely new adds with `42901`. There is no legacy backfill or
  separate cap-exemption state. User 1's existing over-cap account is covered by an explicit,
  durable/long-term manual premium grant as an operational exception, not by grandfathering.
- **Policy revisit:** reopen the grandfathering question if a future bulk import reintroduces
  pre-cap accounts.
- **Status endpoint:** `GET /Entitlement/Status` (authenticated) returns
  `{ plan, premiumPeriod, premiumExpiresAt, savedWordCount, wordCap }`. `premiumPeriod` is
  `monthly` or `yearly` for a known active Apple subscription and `null` for free, expired,
  manual, or unknown-product entitlements.

Apple receipt verification populates the entitlement row through `POST /Entitlement/VerifyApple`;
Google Play purchases use `POST /Entitlement/VerifyGoogle`.

## Explanation speech ranges

Vocabulary responses keep the existing `MarkdownExplanation` text and add the optional
`speechRanges` field. Each range is a zero-based UTF-16 half-open interval `{ "start": n,
"end": n }` into the exact clean Markdown string, so clients can highlight learning-language
text without parsing model annotations. The ranges are sorted and non-overlapping; a new
unmarked explanation returns `[]`.

Rows created before this contract have no private source and return `speechRanges: null` as a
legacy signal. The server-only `AnnotatedMarkdownExplanation` source is never serialized, and
the additive field is ignored by clients that use the existing response model.

## Email verification

Authenticated users can request a verification link with `POST /Account/SendVerificationEmail`.
The browser link is `GET /Account/VerifyEmail?token=...`; tokens are single-use, expire after 24
hours, and are limited to three sends per user per hour. `GET /User/MyProfile` exposes the
client-facing `emailVerified` flag.

Configure the Resend provider with `EmailVerification:ApiKey`, `EmailVerification:FromAddress`,
`EmailVerification:FromName`, and `EmailVerification:VerificationUrl`. The API key and sender
address are deployment settings, not repository contents.

NewWords currently has no email-change endpoint; if one is added later, it must reset
`emailVerified` and invalidate outstanding verification tokens.

## Password reset

`POST /Account/RequestPasswordReset` takes `{"email":"..."}` without a login and always gives the same
answer, whether or not the address has an account. An account with a password gets a link that works
once, for 1 hour; a newer link replaces older ones. A Google- or Apple-only account gets a mail that
names its sign-in method instead. A mail that cannot be sent is only logged.

The link opens `GET /Account/ResetPassword?token=...`, a small page that posts the new password (at
least 6 characters) to the same path. A successful reset also marks the email as verified and clears
the failed-login limit, and it ends every session of the account.

Mail uses the Resend settings above, plus:

- `EmailVerification:PasswordResetUrl`: absolute URL of the reset page.
- `Auth:PasswordResetRequestLimitPerHour`: reset mails per account per rolling hour (default 3), read
  live. Like the other hourly limits, the count is kept in memory and restarts with the service.

## First password for a Google or Apple account

`POST /Account/SetPassword` sets the password of the signed-in account when it has none, so that
email and password login works too. It never replaces a password. The body is
`{"newPassword":"...","provider":"google","idToken":"..."}`: `provider` is `google` or `apple`, and
`idToken` is a new ID token of a Google or Apple account that is already linked to this account.
Sessions and provider links stay as they are.

| `errorCode` | Meaning |
| --- | --- |
| `40301` | The ID token is missing, invalid, or not linked to this account |
| `40902` | The account already has a password |

A password that is too short gives the default error code and a message, as in the password reset.

## Google sign-in

`POST /Auth/GoogleLogin` accepts a Google ID token in `idToken` and returns the same JWT session
shape as password login. New clients may also send `nativeLanguage` and `learningLanguage`; both
default independently to `en` when omitted so a new account always has usable language values. A
new Google account has `languageSetupCompleted: true` only when both language fields are supplied;
an omitted or partial pair remains `false`, even when its stored defaults are equal. The API validates
the token audience against `GoogleOAuth:ClientId` and fetches Google's signing certificates at
runtime, so production must allow outbound HTTPS access to Google's authentication endpoints.

Google links an existing account only when both Google and NewWords report the email as verified.
An existing unverified email is refused with instructions to verify it in Settings first.

`DELETE /account/delete` uses the current JWT session. Accounts with a password must send a JSON
body containing `{"password":"<account password>"}`; Google-only accounts may
send an empty body. Legacy `{"idToken":"..."}` bodies are ignored, and do not satisfy the
password requirement for password accounts. After deletion, the account's tokens get HTTP 401 on
every device.

### Production operator steps

1. The OAuth clients (web, iOS, Android) are in Google Cloud project `new-words-api`.
2. The GitHub repository variable `PRODUCTION_GOOGLE_OAUTH_CLIENT_ID` holds the **web** client ID,
   the audience of the ID tokens from every platform. A change takes effect at the next production
   deploy. No Google client secret is needed or committed.
3. Keep outbound HTTPS access to Google authentication/certificate endpoints available to the API.

## Sign in with Apple

`POST /Auth/AppleLogin` accepts an Apple identity token in `idToken` and an optional
`authorizationCode`, plus optional `nativeLanguage` and `learningLanguage` fields. It returns the
same JWT session shape as password and Google login. A new Apple account follows the same explicit
pair rule for `languageSetupCompleted`; token-only clients remain incomplete with usable default
language values. Apple subjects are matched first. A verified non-relay email may link an existing verified account;
private-relay emails never link by email, but a first-time relay sign-in creates an account using
that relay address. An already-used relay address and a token without an email are rejected.

For an Apple-only account, `DELETE /account/delete` uses the current JWT session and accepts an
empty body. Accounts with a password must send `{"password":"<account password>"}` instead;
legacy `idToken` fields are ignored. Stored Apple refresh tokens are revoked before local
deletion; a provider outage is logged and does not block deletion.

All password, Google, and Apple login responses include the existing language fields plus the
boolean `languageSetupCompleted`. `GET /User/MyProfile` exposes that persisted value and the
boolean `hasPassword`; the latter tells the client whether account deletion needs a password.
Email registration sets `languageSetupCompleted` to `true` because both language fields are
required. The flag is controlled by registration and successful language updates; it is not an
accepted update request field.

### Production operator steps

1. In Apple Developer, enable Sign in with Apple for the native App ID
   `com.shukebeta.newwords` and create a Sign in with Apple key. The native flow uses this bundle
   ID as its client ID; a Services ID is not required unless a future web flow is added.
2. Set GitHub repository variables `PRODUCTION_APPLE_SIGN_IN_CLIENT_ID` (the bundle ID),
   `PRODUCTION_APPLE_SIGN_IN_TEAM_ID`, and `PRODUCTION_APPLE_SIGN_IN_KEY_ID`. Store the base64
   encoded `.p8` PEM as the repository secret `PRODUCTION_APPLE_SIGN_IN_PRIVATE_KEY_B64`.
3. Run the manually gated `Deploy NewWords.Api to production` workflow. Empty values emit a
   warning and leave placeholders in place; they do not crash-loop the service. Redis is registered
   last, so `newwords.api:AppleSignIn:*` overrides substituted `appsettings.json` values.
4. Keep outbound HTTPS access to `appleid.apple.com` available for JWKS, token exchange, and
   revocation.

## App Store subscriptions

`POST /Entitlement/VerifyApple` verifies the authoritative StoreKit 2 transaction with Apple's App
Store Server API before granting the server-side premium entitlement. An unset `AppStore:Environment`
tries Production first and falls back to Sandbox for a transaction-not-found response or a
Production HTTP 401; a Sandbox failure still rejects the transaction.

### Production operator steps

1. The committed App Store bundle ID is `com.shukebeta.newwords`.
2. Set repository variables `PRODUCTION_APP_STORE_KEY_ID` and `PRODUCTION_APP_STORE_ISSUER_ID`.
3. Store the base64-encoded App Store `.p8` key as the repository secret
   `PRODUCTION_APP_STORE_PRIVATE_KEY_B64`.
4. Run the manually gated `Deploy NewWords.Api to production` workflow. Empty values emit a named
   warning and leave placeholders in place; they do not crash-loop the service.

## Google Play subscriptions

`POST /Entitlement/VerifyGoogle` reads the purchase token with the Play Developer API
(`purchases.subscriptionsv2.get`) and grants premium until the subscription expires. Until the
settings below are set, it refuses every purchase with error `42907`.

### Production operator steps

1. The committed Android package name is `com.shukebeta.newwords`.
2. In Google Cloud, enable the Google Play Android Developer API and create a service account with a
   JSON key. In Play Console, give that account access to the app's orders and subscriptions.
3. Set the repository variable `PRODUCTION_GOOGLE_PLAY_ALLOWED_PRODUCT_IDS` to the comma-separated
   subscription product IDs, for example `premium_monthly,premium_yearly`.
4. Store the JSON key as the repository secret `PRODUCTION_GOOGLE_PLAY_SERVICE_ACCOUNT_B64`, encoded
   as base64 on one line (`base64 -w0 key.json`).
5. Run the manually gated `Deploy NewWords.Api to production` workflow. Empty values emit a named
   warning and leave placeholders in place; they do not crash-loop the service.
