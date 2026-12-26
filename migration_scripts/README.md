# Database Migration Scripts

This directory contains all database migration scripts for the NewWords.Api project.

## How migrations are applied (issue #41)

Production deploys apply pending migrations **automatically**. `apply_migrations.sh`
runs on the VPS during deploy — from the new release directory, before the switch
to it — via the *Apply DB migrations* step in
`.github/workflows/deploy_to_production.yml`. If it fails, the deploy fails
**before** the restart, so the new code never starts against a stale schema.

**Only add.** The previous release serves while migrations run, and again after a
rollback, which does not undo them. New columns are nullable or have a default. Drop
or rename a column or table in a later release, once no kept release uses it. See
[Production deployment and rollback](../documents/production-deployment.md).

The runner is ledger-based and idempotent:

- A `schema_migrations` table records every applied filename.
- Only `NN_*.sql` files (numeric prefix) are considered, applied in numeric order.
- Each script runs **once**; re-deploys skip already-applied scripts, and each
  script is itself `INFORMATION_SCHEMA`-guarded / `CREATE TABLE IF NOT EXISTS`.
- DB credentials are read from the deployed `appsettings.json`
  `DatabaseConnectionOptions.ConnectionString` (override with
  `MYSQL_HOST/PORT/USER/DB/PASSWORD`); the password is passed via a `0600`
  `--defaults-file`, never on a process command line.
- `mysql` client is required on the VPS (the old manual `source` step already
  assumed it); the step fails loudly if it is absent.

Add a new migration by dropping a `NN_<name>.sql` file here (idempotent SQL, next
number in sequence). The next deploy applies and records it. Preview locally with:

```bash
DRY_RUN=1 APPSETTINGS=/path/to/appsettings.json bash migration_scripts/apply_migrations.sh
```

### ⚠️ One-time precondition before the FIRST automated deploy

The **first** run creates the `schema_migrations` ledger and **seeds every script
present as a baseline — recording them as applied WITHOUT executing them**, because
an existing production DB already contains 01-08 (pre-existing) and 09/10 (applied
by the manual incident mitigation below).

**Therefore any outstanding migration MUST be applied to the production DB by hand
before the first automated deploy lands.** If it is not, the baseline silently
records it as applied and the schema/code drift is baked in — the exact bug this
automation exists to prevent. For the #41 incident that means running, once, first:

```sql
source migration_scripts/09_word_explanations_pending_status.sql
source migration_scripts/10_user_entitlements.sql
```

If the first automated deploy has **not** happened yet, `11_word_explanations_drop_pending_status.sql`
belongs in that same manual list (run it last, and only after the pre-deploy fill step documented in
its section below) — otherwise the baseline records it as applied without executing it and the
`Status`/`RetryCount` columns stay behind while the code no longer maps them.

(Both are idempotent; re-running is safe.) A fresh, empty database has no baseline
to preserve, so run all scripts manually once before the first deploy there too.

The manual `source NN.sql` steps documented per-migration below remain valid as an
**emergency / first-time bootstrap** path, but are no longer the normal route.

## Migration History

### 01-03: WordCollection Language Field Removal Migration
This migration removes the `Language` field from the `WordCollection` table to simplify the architecture and eliminate language detection ambiguity.

### 04-05: Per-User Story Read Tracking Migration
This migration implements per-user read tracking for stories, fixing the issue where `Stories.FirstReadAt` was story-level instead of per-user.

### 06: UserWords UpdatedAt Field Migration
This migration adds an `UpdatedAt` field to the `UserWords` table to enable sorting the user's vocabulary timeline by last interaction time instead of first addition time.

### 07: Multiple Explanations Support Migration
This migration adds `WordCollectionId` to the `UserWords` table and updates the unique constraint to enable multiple AI-generated explanations per word with user-specific default selection.

### 09: Pending Explanation Status Migration — **superseded by 11**
This migration added `Status` (`TINYINT NOT NULL DEFAULT 0`; `0 = Ready`, `1 = Pending`) and `RetryCount` (`INT NOT NULL DEFAULT 0`) to the `WordExplanations` table, plus an index on `Status`, to back the pending-explanation flow (a placeholder row written when every LLM agent failed at add-word time, filled later by inline re-add retry or a background worker). **That mechanism was removed in issue #52** and migration `11` drops both columns and the index. `09` is kept only for history — on a fresh database it still runs first (adding the columns) and `11` then removes them, which is harmless.

### 10: User Entitlements Table Migration
This migration creates the `UserEntitlements` table backing server-side subscription state (issue #37): `Id` (PK), `UserId` (unique), `PremiumExpiresAt` (`BIGINT NULL`, unix seconds), `Store` (`VARCHAR(32) NULL`), `OriginalTransactionId` (`VARCHAR(255) NULL`), `CreatedAt`/`UpdatedAt` (`BIGINT NOT NULL`). A user is premium iff `PremiumExpiresAt` is non-null and greater than now. The table powers the `GET /Entitlement/Status` endpoint and the non-premium 500-word free cap enforced in `AddUserWordAsync` before any LLM call. The cap applies uniformly to non-premium accounts, including accounts created before issue #37; existing over-cap words remain, but there is no legacy backfill or separate cap-exemption state, and new adds at the cap return `42901`. User 1's existing manual premium grant is the explicit durable/long-term operational exception. Reopen the grandfathering question if a future bulk import reintroduces pre-cap accounts. Store receipt verification (which populates `Store` / `OriginalTransactionId`) is a separate ticket. Fully idempotent (`CREATE TABLE IF NOT EXISTS` + existence-checked unique index).

### 11: Drop Pending Explanation Status Migration
This migration reverts `09`: an add now returns a real explanation or fails (issue #52), so no row
can ever be `Pending` again. It deletes every remaining `Status = 1` row **and the `UserWords` rows
pointing at it**, then drops `IX_WordExplanations_Status`, `RetryCount`, and `Status` — in that
order, so no placeholder row survives to later read as a real explanation. Fully idempotent: once
the columns are gone, every step is a no-op.

**The whole sequence runs under an explicit write lock.** Migrations are applied while the
*outgoing* service is still serving requests; it is restarted afterwards. Without a barrier the old
build could commit a fresh `Status = 1` placeholder in the window between the delete and the column
drop, and the new build would read that row as a real explanation. So the script holds
`LOCK TABLES WordExplanations WRITE, UserWords WRITE` (plus the aliases the join needs — locked-tables
mode requires each alias to be locked by name) across both the deletes and the DDL in one session: a
concurrent add blocks until the lock is released and then fails against the new schema, because its
INSERT names `Status`/`RetryCount` (SqlSugar maps the whole entity). Nothing is persisted and no
placeholder can slip in. Consequences worth knowing:

- The DB user needs `LOCK TABLES` in addition to `DELETE` and `ALTER`; without it the script fails
  and the deploy stops before the restart (safe, but it blocks the deploy).
- All `INFORMATION_SCHEMA` probes are evaluated *before* the lock, since locked-tables mode
  restricts the session to the locked tables.
- Adds queue for the duration of the migration and the outgoing build's writes then fail for the
  few seconds until the restart — deliberately, in exchange for the guarantee.

**Pre-deploy operator step (the final best-effort fill pass).** Deploys apply migrations *before*
the service restart, so no code shipped with this migration can fill pending rows ahead of the
column drop — only the *outgoing* build's `ExplanationRetryBackgroundService` (every 30 min) and its
inline re-add retry can. So before triggering the manual production deploy that carries `11`:

```sql
SELECT COUNT(*) FROM WordExplanations WHERE Status = 1;   -- anything to save?
UPDATE WordExplanations SET RetryCount = 0 WHERE Status = 1;  -- re-arm rows parked at the cap
```

then wait at least one worker cycle (30 min) and re-check the count. Whatever is still pending when
the deploy runs is deleted by this migration — those users must re-add the word, which now either
returns a real explanation or fails.

### 12: Email Verification
This migration adds `Users.EmailVerified` (default `0`) and creates the
`EmailVerificationToken` table. Tokens contain only a SHA-256 hash of the single-use link token,
expire after 24 hours, and are indexed by user and creation time for the three-per-hour send
limit. The migration is idempotent and is applied by the deploy runner before the service restart.

### 13: External Login Identities
This migration creates `UserExternalLogin`, which links a provider subject (currently Google) to a
NewWords user. `(Provider, ProviderSubject)` is unique, `UserId` is indexed, and `RefreshToken` is
nullable for the future Apple integration. It is idempotent and is applied by the deploy runner
before the service restart.

### 14: Private Annotated Explanation Source
This migration adds the nullable `WordExplanations.AnnotatedMarkdownExplanation` TEXT column. New
LLM explanations keep their `[[target:...]]` source there so the API can derive clean Markdown and
UTF-16 speech ranges without exposing model annotations. Existing rows remain valid with a null
source and legacy null `speechRanges`. The migration is idempotent and is applied before the
service restart.

### 15: Explicit Language Setup Completion
This migration adds the non-null `Users.LanguageSetupCompleted` flag with a default of `1`.
Existing accounts keep their `NativeLanguage` and `CurrentLearningLanguage` values and are treated
as complete, including legacy accounts whose codes happen to be equal. New password registrations,
explicit external-login pairs, and successful language updates set the flag explicitly; external
accounts created without a complete pair remain incomplete. The migration is idempotent and is
applied before the service restart.

### 16: Store Purchase Binding
This migration creates `StorePurchaseBinding`, which records the account that first verifies a
store purchase identity. `Store` + `OriginalTransactionId` has a unique index, so concurrent
verification requests can grant a purchase to only one account; `UserId` has a lookup index for
account deletion. Existing manual `UserEntitlements` rows need no backfill. The migration is
idempotent and is applied before the service restart.

### 17: User Entitlement Product ID
This migration adds the nullable `UserEntitlements.ProductId` column. Verified Apple receipts store
their product identifier (`premium_monthly` or `premium_yearly`) so the status endpoint can return
`premiumPeriod` as `monthly` or `yearly`; manual grants, legacy rows, and unknown products return
null for that field. Existing rows need no backfill. The `INFORMATION_SCHEMA` guard makes the
migration idempotent and it is applied before the service restart.

### 18: Story Gloss Native Language
This migration adds the nullable `Stories.NativeLanguage` column and backfills it from the owning
user's `Users.NativeLanguage`, copying the stored value exactly (including an empty string). Stories
whose owner no longer exists remain nullable. New stories persist the owner's native language used
for generated glosses. The column guard and repeatable backfill make the migration idempotent and it
is applied before the service restart.

### 19: Word Lookup Forms
This migration creates `WordLookupForm`, which maps a looked-up form that the model corrected
(`applw`) to its canonical `WordCollection` row, per learning and explanation language. The unique
index on the form and both languages keeps one mapping when two first lookups race. `Form` uses the
`utf8mb4_bin` collation, so forms that differ only by accent stay separate. Rows are written as users
look words up; there is no backfill. The migration is idempotent and is applied before the service
restart.

### 21: Accent-Sensitive Words
This migration changes `WordCollection.WordText` from `utf8mb4_0900_ai_ci` to `utf8mb4_0900_as_cs`, so
words that differ only by an accent (`schon` / `schön`) or by kana (`かき` / `かぎ`, `びょういん` /
`びよういん`) get their own rows. `UQ_WordCollection_WordText` stays. The column is now also
case-sensitive, so existing rows are lower-cased first, as `NormalizeWord` does for new ones.

It then repairs explanations stored under such a neighbour's row: it creates the missing
`WordCollection` row and points those explanations, and the `UserWords` rows that use them, to it.
Words that a learner saved with the other word's explanation stay as they are, because the database
does not record what was typed. The migration is idempotent and is applied before the service restart.

Changing the collation rebuilds the table and leaves its statistics at 0 rows. The repair then does not
finish on production-size data, so the script refreshes the statistics with `ANALYZE TABLE` first and
fixes the join order with `STRAIGHT_JOIN`.

### 22: Story Progress per Language
This migration creates `UserStoryProgress`, which replaces `Users.LastStoryGenerationAt` with one value
per user and learning language. The old column stays, because the previous version still uses it until
the restart. For each user and language with stories from the user's own words, the script adds a row
with the time the newest used word was added. Words added after that can be used again, including words
lost by an earlier language switch. Stories from custom words are not counted. Existing rows are never
changed, so the migration is idempotent. It is applied before the service restart.

### 23: Password Reset Tokens
This migration creates the `PasswordResetToken` table for password-reset links. It has the columns of
`EmailVerificationToken` but is separate, so a verification link can never reset a password. Links
expire after 1 hour and only their SHA-256 hash is stored. The migration is idempotent and is applied
by the deploy runner before the service restart.

## Migration Steps

### Phase 1: Analysis
1. **Run analysis script:**
   ```sql
   source 01_analyze_duplicates.sql
   ```
   - Review the duplicate analysis results
   - Note which words have multiple language entries
   - Understand the scope of data consolidation needed

### Phase 2: Data Consolidation
2. **Run merge script:**
   ```sql
   source 02_merge_duplicates.sql
   ```
   - **CRITICAL:** This script modifies data. Ensure you have a backup.
   - Updates `WordExplanation` foreign key references
   - Merges duplicate `WordCollection` records by summing `QueryCount`
   - Soft-deletes duplicate records (keeps earliest `CreatedAt`)
   - Creates audit log in temporary `merge_log` table

3. **Verify merge results:**
   - Check that `Orphaned WordExplanations` count is 0
   - Check that `Remaining Duplicates` count is 0
   - Review `merge_log` table for audit trail

### Phase 3: Code Deployment
4. **Deploy updated codebase:**
   - The code changes have already been made
   - Deploy the updated application with removed `Language` field references
   - Test that word addition and explanation generation still work

### Phase 4: Schema Update
5. **Run final migration:**
   ```sql
   source 03_drop_language_column.sql
   ```
   - **IMPORTANT:** Permanently deletes soft-deleted records first (required for unique index)
   - Drops old unique index `WordText` (WordText + Language)
   - Creates new unique index `UQ_WordCollection_WordText` (WordText only)
   - Drops the `Language` column
   - Verifies no duplicates remain

**Note:** The cleanup of soft-deleted records is now integrated into step 3 since it's required before creating the new unique index.

## Rollback Plan

If you need to rollback:

1. **Before running merge script:** Simply restore from backup
2. **After running merge script:**
   - Use the `merge_log` table to identify what was changed
   - Restore from backup (recommended)
   - Or manually recreate duplicate records if backup is not available

## Key Changes Made

### Database Schema:
- **Before:** `WordCollection` had `Language` field with compound unique key
- **After:** `WordCollection` has only `WordText` with simple unique key

### Code Logic:
- **Before:** Complex language-based matching in `_HandleWordCollection`
- **After:** Simple text-based lookup, language-agnostic storage

### WordExplanation:
- **No changes** - Still maintains `LearningLanguage` from user profile
- Foreign key integrity preserved through merge script

## Benefits

1. **Simplified Logic:** No more language detection for storage
2. **Better Accuracy:** User's `LearningLanguage` always correct from profile
3. **Unified Tracking:** `QueryCount` represents total popularity across languages
4. **Reduced Complexity:** One record per unique word text

## Testing Checklist

After WordCollection migration:
- [ ] Can add new words via API
- [ ] Word explanations generate correctly
- [ ] `QueryCount` increments properly
- [ ] No duplicate `WordText` entries exist
- [ ] `WordExplanations` foreign keys are valid
- [ ] Bulk explanation generation works (`FillWordExplanationsTable`)
- [ ] Duplicate records permanently removed

---

## Per-User Story Read Tracking Migration (04-05)

### Overview
Fixes the design issue where `Stories.FirstReadAt` was story-level instead of per-user, preventing proper read tracking when users discover stories created by others.

### Migration Steps

#### Phase 1: Create Infrastructure & Migrate Data
1. **Run migration script:**
   ```sql
   source 04_user_story_reads_migration.sql
   ```
   - Creates `UserStoryReads` table with proper indexes (re-runnable)
   - Migrates existing `Stories.FirstReadAt` data to preserve read status
   - Skips duplicate entries if script is run multiple times
   - Verifies migration completed successfully

#### Phase 2: Code Deployment
2. **Deploy updated codebase:**
   - Updated service layer with optimized SqlSugar joins
   - Removed ownership restriction from `MarkStoryAsReadAsync`
   - `Story.FirstReadAt` becomes computed property (user-context-aware)

#### Phase 3: Schema Cleanup (Optional)
3. **Run cleanup script after verification:**
   ```sql
   source 05_cleanup_stories_firstreadat.sql
   ```
   - **Optional:** Removes old `FirstReadAt` column from `Stories` table (re-runnable)
   - Safely checks if column exists before dropping
   - Run only after confirming everything works correctly

### Key Changes

#### Database Schema:
- **Before:** `Stories.FirstReadAt` (story-level, single timestamp)
- **After:** `UserStoryReads` table (per-user read tracking)

#### API Behavior:
- **Before:** `MarkStoryAsReadAsync` only worked for story owners
- **After:** Any user can mark any story as read
- **Frontend:** Zero changes needed - API contracts unchanged

#### Performance:
- **Before:** N+1 queries in `ConvertToStoryDtosAsync`
- **After:** Single query with LEFT JOINs for favorites and read status

### Benefits

1. **Proper Read Tracking:** Users can read stories from Story Square
2. **Zero Frontend Changes:** `StoryDto.FirstReadAt` still works as expected
3. **Better Performance:** Single optimized query instead of multiple lookups
4. **Data Preservation:** All existing read data migrated safely

### Testing Checklist

After migration:
- [ ] Story Square shows stories from other users
- [ ] Users can mark any story as read (not just their own)
- [ ] Read status persists correctly per user
- [ ] Stories show proper read status in all endpoints
- [ ] Favorite functionality still works
- [ ] Migration preserved all existing read data

---

## UserWords UpdatedAt Field Migration (06)

### Overview
Adds `UpdatedAt` field to `UserWords` table to support re-adding words to bump them to the front of the user's vocabulary timeline. Previously, words were sorted only by `CreatedAt` (first addition), but the design requires sorting by last interaction (`UpdatedAt`).

### Migration Steps

#### Phase 1: Run Migration Script
1. **Run migration:**
   ```sql
   source 06_userwords_updatedat.sql
   ```
   - Adds `UpdatedAt` column to `UserWords` table
   - Initializes existing records with `UpdatedAt = CreatedAt`
   - Makes column NOT NULL with default value
   - Verifies all records have `UpdatedAt` set

#### Phase 2: Code Already Deployed
2. **Code changes:**
   - `UserWord` entity: Added `UpdatedAt` property
   - `VocabularyService.GetUserWordsAsync`: Changed sorting from `CreatedAt` to `UpdatedAt`
   - `VocabularyService._HandleUserWord`: Updates `UpdatedAt` when user re-adds existing word
   - `WordExplanation` entity: Added ignored `UpdatedAt` property for API response

### Key Changes

#### Database Schema:
- **Before:** `UserWords` had only `CreatedAt` (first addition timestamp)
- **After:** `UserWords` has both `CreatedAt` and `UpdatedAt` (last interaction timestamp)

#### API Behavior:
- **Before:** Re-adding an existing word did nothing (word stayed at original position)
- **After:** Re-adding a word updates `UpdatedAt` and moves it to front of timeline
- **Frontend:** Zero changes needed - sorting now reflects last interaction

### Benefits

1. **Better UX:** Re-adding a word bumps it to the front of the timeline
2. **Data Preservation:** All existing words keep their original `CreatedAt`
3. **Backward Compatible:** Existing records initialized with `UpdatedAt = CreatedAt`
4. **Performance:** Same query performance with indexed sorting

### Testing Checklist

After migration:
- [ ] Existing words show in timeline (sorted by original creation date initially)
- [ ] Re-adding an existing word moves it to the front of the timeline
- [ ] New words appear at the front of the timeline
- [ ] API returns both `CreatedAt` and `UpdatedAt` in response
- [ ] All UserWords records have non-null `UpdatedAt` values
- [ ] Performance improved (check query execution plans)

---

## Multiple Explanations Support Migration (07)

### Overview
Adds `WordCollectionId` to `UserWords` table and updates the unique constraint from `(UserId, WordExplanationId)` to `(UserId, WordCollectionId)`. This enables the system to store multiple AI-generated explanations per word (from different models) while allowing each user to choose their preferred default explanation.

### Design Principles
- **Shared Explanations**: All users benefit from AI-generated explanations (no per-user generation)
- **Only Add, Never Delete**: `RefreshExplanation` creates new records, preserving history
- **Smart Model Selection**: Automatically uses next unused AI model when refreshing
- **User-Specific Default**: Each user can select their preferred explanation version

### Migration Steps

#### Phase 1: Run Migration Script
1. **Run migration:**
   ```sql
   source 07_multiple_explanations.sql
   ```
   - Adds `WordCollectionId` column to `UserWords`
   - Populates from existing `WordExplanation` relationships
   - **Step 4**: Dynamically finds and drops FK constraints (no hardcoded names)
   - **Step 5**: Drops old unique index `UQ_UserWords_UserId_WordId`
   - **Step 6**: Creates new unique index `UQ_UserWords_UserId_WordCollectionId` (ASC)
   - **Step 7**: Adds performance index on `WordCollectionId`
   - **Step 8**: Recreates FK constraints (checks existence first)
   - Fully idempotent - safe to run multiple times
   - Environment-agnostic - works with any FK naming convention

#### Phase 2: Code Already Deployed
2. **Backend changes:**
   - `UserWord`: Added `WordCollectionId` field
   - `ExplanationsResponse`: New DTO for multiple explanations
   - `VocabularyService.RefreshUserWordExplanationAsync`: Rewritten to create new records
   - `VocabularyService.GetAllExplanationsForWordAsync`: New method
   - `VocabularyService.SwitchUserDefaultExplanationAsync`: New method
   - New API endpoints for browsing and switching explanations

3. **Frontend changes:**
   - `ExplanationsResponse` entity
   - API and service layer methods
   - `VocabularyProvider`: Caching and switching logic
   - `WordDetailScreen`: Version navigator, default indicator, browsing UI

### Key Changes

#### Database Schema:
- **Before:** `UserWords` uniquely identified by `(UserId, WordExplanationId)`
- **After:** `UserWords` uniquely identified by `(UserId, WordCollectionId)`
- **Migration Process:** Drops FK → Drops old index → Creates new index → Recreates FK
- **Impact:** One UserWord per user per word, but WordExplanationId can change

#### API Behavior:
- **Before:** `RefreshExplanation` updated existing record in-place
- **After:** `RefreshExplanation` creates new `WordExplanation` record with different model
- **New Endpoints:**
  - `GET /vocabulary/explanations/{wordCollectionId}/{learningLanguage}/{explanationLanguage}` - Get all versions
  - `PUT /vocabulary/switch-explanation/{wordCollectionId}/{explanationId}` - Switch default

#### User Experience:
- **Before:** One explanation per word, refresh overwrites
- **After:** Multiple explanations browsable, user picks favorite

### Benefits

1. **Diverse Perspectives**: Users see explanations from multiple AI models
2. **No Data Loss**: Historical explanations preserved
3. **User Choice**: Each user picks their preferred explanation style
4. **Shared Resources**: All users benefit from generated explanations
5. **Smart Generation**: Automatically uses next unused model

### Data Integrity

The migration ensures:
- All existing `UserWords` get valid `WordCollectionId` from their current `WordExplanation`
- Unique constraint prevents duplicate entries
- Foreign key relationships remain valid
- No data loss during constraint change

### Migration Robustness

Key improvements for production safety:
- **Dynamic FK Discovery**: Queries actual FK names from `INFORMATION_SCHEMA` instead of hardcoding
- **No sql_notes Suppression**: Clean error handling without hiding warnings
- **Environment Agnostic**: Works with any FK naming convention (ORM-generated or custom)
- **Index Optimization**: Uses default ASC for simplicity and consistency
- **Full Idempotency**: Every step checks existence before action

### Testing Checklist

After migration:
- [ ] All UserWords have valid `WordCollectionId` set
- [ ] Unique constraint `UQ_UserWords_UserId_WordCollectionId` exists
- [ ] Old index `UQ_UserWords_UserId_WordId` removed
- [ ] Foreign key constraints properly recreated
- [ ] No data inconsistencies (check verification query)
- [ ] Can browse multiple explanations in word detail screen
- [ ] Can switch default explanation
- [ ] Refresh creates new explanation (doesn't overwrite)
- [ ] Refresh uses next unused AI model
- [ ] UI shows version navigator (1/3, 2/3, etc)
- [ ] Default explanation marked with star
- [ ] Cache invalidation works after refresh/switch

---

## Review Loop State Migration (20)

`20_user_word_review.sql` adds `ReviewLevel`, `SeenCount`, `NextDueDate` and `LastGradedDate` to
`UserWords`, then schedules existing words: newest first, 5 a day per user, starting on the UTC date
it runs. `Status` is not touched. Only rows with `NextDueDate = 0` are scheduled, so a second run
changes nothing that is already scheduled.

Check the schedule after the deploy (at most 5 words per user and day):

```sql
SELECT UserId, NextDueDate, COUNT(*) FROM UserWords GROUP BY UserId, NextDueDate ORDER BY 1, 2;
```
