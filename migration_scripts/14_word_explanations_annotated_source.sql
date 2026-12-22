USE NewWords;

-- Keep the model's server-only annotation source separate from the clean public Markdown.
-- The INFORMATION_SCHEMA guard makes this safe for repeated deploys and existing databases.
SET @column_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'WordExplanations'
      AND COLUMN_NAME = 'AnnotatedMarkdownExplanation'
);

SET @add_column_sql = IF(
    @column_exists = 0,
    'ALTER TABLE WordExplanations ADD COLUMN AnnotatedMarkdownExplanation TEXT NULL AFTER MarkdownExplanation',
    'SELECT 1'
);

PREPARE stmt FROM @add_column_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SELECT IF(@column_exists = 0,
    'Added WordExplanations.AnnotatedMarkdownExplanation',
    'WordExplanations.AnnotatedMarkdownExplanation already exists') AS Step1_Status;
