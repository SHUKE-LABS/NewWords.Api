USE NewWords;

-- Per-user review state on UserWords (issue #117). Dates are calendar dates stored as yyyyMMdd.
-- NextDueDate = 0 means "not scheduled yet": the backfill below only touches such rows, so running
-- this script again changes nothing. The defaults let the previous app version keep inserting rows
-- until the restart; a word added in that gap is due at once. Status is not used or changed.

SET @add_sql = IF(
    (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'UserWords' AND COLUMN_NAME = 'ReviewLevel') = 0,
    'ALTER TABLE UserWords ADD COLUMN ReviewLevel INT NOT NULL DEFAULT 0',
    'DO 0');
PREPARE stmt FROM @add_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SET @add_sql = IF(
    (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'UserWords' AND COLUMN_NAME = 'SeenCount') = 0,
    'ALTER TABLE UserWords ADD COLUMN SeenCount INT NOT NULL DEFAULT 0',
    'DO 0');
PREPARE stmt FROM @add_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SET @add_sql = IF(
    (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'UserWords' AND COLUMN_NAME = 'NextDueDate') = 0,
    'ALTER TABLE UserWords ADD COLUMN NextDueDate INT NOT NULL DEFAULT 0',
    'DO 0');
PREPARE stmt FROM @add_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SET @add_sql = IF(
    (SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
     WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'UserWords' AND COLUMN_NAME = 'LastGradedDate') = 0,
    'ALTER TABLE UserWords ADD COLUMN LastGradedDate INT NULL',
    'DO 0');
PREPARE stmt FROM @add_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- Spread each user's words newest first, 5 a day, starting today (UTC).
UPDATE UserWords AS word
INNER JOIN (
    SELECT Id, ROW_NUMBER() OVER (PARTITION BY UserId ORDER BY CreatedAt DESC, Id DESC) AS Position
    FROM UserWords
    WHERE NextDueDate = 0
) AS ranked ON ranked.Id = word.Id
SET word.NextDueDate =
    CAST(DATE_FORMAT(UTC_DATE() + INTERVAL ((ranked.Position - 1) DIV 5) DAY, '%Y%m%d') AS UNSIGNED);

SELECT 'UserWords review state is present and existing words are scheduled' AS Status;
