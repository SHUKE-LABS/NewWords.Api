USE NewWords;

-- Raising SessionVersion ends all JWT sessions of the user (issue #144). JWTs issued before this
-- column existed count as version 0, so existing sessions stay valid. Safe to run more than once.
SET @session_version_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'Users'
      AND COLUMN_NAME = 'SessionVersion'
);

SET @add_session_version_sql = IF(
    @session_version_exists = 0,
    'ALTER TABLE Users ADD COLUMN SessionVersion INT NOT NULL DEFAULT 0 AFTER PasswordHash',
    'SELECT 1'
);

PREPARE stmt FROM @add_session_version_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
