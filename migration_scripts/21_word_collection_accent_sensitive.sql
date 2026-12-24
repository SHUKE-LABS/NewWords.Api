USE NewWords;

-- Words that differ only by an accent are different words, so WordCollection.WordText now compares
-- accents, case and kana size (issue #121). Explanations stored under another word's row then move
-- to a row of their own. Safe to run more than once.

SET @word_collation = (
    SELECT COLLATION_NAME
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'WordCollection'
      AND COLUMN_NAME = 'WordText'
);

-- Step 1: lower-case old rows, as NormalizeWord does for new ones. The new collation would otherwise
-- hide a row stored as Haus from a lookup of haus. The old unique index already ignores case, so this
-- cannot create duplicates.
SET @lower_sql = IF(
    @word_collation = 'utf8mb4_0900_as_cs',
    'DO 0',
    'UPDATE WordCollection SET WordText = LOWER(WordText) WHERE LOWER(WordText) COLLATE utf8mb4_bin <> WordText');
PREPARE stmt FROM @lower_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- Step 2: change the collation. MODIFY keeps UQ_WordCollection_WordText.
SET @modify_sql = IF(
    @word_collation = 'utf8mb4_0900_as_cs',
    'DO 0',
    'ALTER TABLE WordCollection MODIFY COLUMN WordText VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_cs NOT NULL');
PREPARE stmt FROM @modify_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- The rebuild leaves the statistics of WordCollection at 0 rows, and step 4 then does not finish on
-- production-size data (issue #137).
ANALYZE TABLE WordCollection, WordExplanations, UserWords;

-- Step 3: add a row for each explained word that shares its row with a word differing by accent.
-- WordExplanations.WordText still ignores accents, so every comparison names its collation.
INSERT INTO WordCollection (WordText, QueryCount, CreatedAt, UpdatedAt)
SELECT DISTINCT LOWER(we.WordText) COLLATE utf8mb4_0900_as_cs, 1, UNIX_TIMESTAMP(), UNIX_TIMESTAMP()
FROM WordExplanations AS we
INNER JOIN WordCollection AS wc ON wc.Id = we.WordCollectionId
LEFT JOIN WordCollection AS target ON target.WordText = LOWER(we.WordText) COLLATE utf8mb4_0900_as_cs
WHERE LOWER(we.WordText) COLLATE utf8mb4_0900_ai_ci = LOWER(wc.WordText) COLLATE utf8mb4_0900_ai_ci
  AND LOWER(we.WordText) COLLATE utf8mb4_0900_as_cs <> LOWER(wc.WordText) COLLATE utf8mb4_0900_as_cs
  AND target.Id IS NULL;

-- Step 4: move those explanations and the UserWords rows that use them. One statement, so an
-- interrupted run cannot move an explanation without its UserWords rows.
-- STRAIGHT_JOIN keeps this join order, so that MySQL never joins WordCollection with itself first.
UPDATE WordExplanations AS we
STRAIGHT_JOIN WordCollection AS wc ON wc.Id = we.WordCollectionId
STRAIGHT_JOIN WordCollection AS target ON target.WordText = LOWER(we.WordText) COLLATE utf8mb4_0900_as_cs
LEFT JOIN UserWords AS uw ON uw.WordExplanationId = we.Id
SET we.WordCollectionId = target.Id,
    uw.WordCollectionId = target.Id
WHERE LOWER(we.WordText) COLLATE utf8mb4_0900_ai_ci = LOWER(wc.WordText) COLLATE utf8mb4_0900_ai_ci
  AND LOWER(we.WordText) COLLATE utf8mb4_0900_as_cs <> LOWER(wc.WordText) COLLATE utf8mb4_0900_as_cs;

SELECT 'WordCollection.WordText is accent-sensitive and misplaced explanations are moved' AS Status;
