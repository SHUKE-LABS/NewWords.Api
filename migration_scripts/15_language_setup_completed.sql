USE NewWords;

-- Persist explicit language-setup intent separately from the selected language codes.
-- Existing accounts default to complete so equal legacy codes are never reinterpreted as
-- an unfinished setup.
SET @language_setup_completed_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'Users'
      AND COLUMN_NAME = 'LanguageSetupCompleted'
);

SET @add_language_setup_completed_sql = IF(
    @language_setup_completed_exists = 0,
    'ALTER TABLE Users ADD COLUMN LanguageSetupCompleted TINYINT(1) NOT NULL DEFAULT 1 AFTER CurrentLearningLanguage',
    'SELECT 1'
);

PREPARE stmt FROM @add_language_setup_completed_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
