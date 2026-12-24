USE NewWords;

-- Record the language used for each story's generated glosses. Existing stories
-- are backfilled from their owner's current native language where that owner
-- still exists; orphaned stories remain NULL. This migration is idempotent.
SET @native_language_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'Stories'
      AND COLUMN_NAME = 'NativeLanguage'
);

SET @add_native_language_sql = IF(
    @native_language_exists = 0,
    'ALTER TABLE Stories ADD COLUMN NativeLanguage VARCHAR(20) NULL AFTER LearningLanguage',
    'SELECT 1'
);

PREPARE stmt FROM @add_native_language_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

UPDATE Stories AS story
INNER JOIN Users AS owner ON owner.Id = story.UserId
SET story.NativeLanguage = owner.NativeLanguage
WHERE story.NativeLanguage IS NULL;

SELECT 'Stories.NativeLanguage is present and existing owned stories are backfilled' AS Status;
