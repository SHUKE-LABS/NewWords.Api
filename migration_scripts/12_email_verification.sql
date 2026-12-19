USE NewWords;

-- Add the verification flag to existing accounts. The column is deliberately not nullable so
-- legacy accounts remain unverified (0) after the migration.
SET @email_verified_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'Users'
      AND COLUMN_NAME = 'EmailVerified'
);

SET @add_email_verified_sql = IF(
    @email_verified_exists = 0,
    'ALTER TABLE Users ADD COLUMN EmailVerified TINYINT NOT NULL DEFAULT 0 AFTER Email',
    'SELECT 1'
);

PREPARE stmt FROM @add_email_verified_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- The raw token is never stored. TokenHash is the SHA-256 hex representation sent by the API.
CREATE TABLE IF NOT EXISTS EmailVerificationToken
(
    Id            BIGINT AUTO_INCREMENT PRIMARY KEY,
    UserId        INT          NOT NULL,
    Email         VARCHAR(200) NOT NULL,
    TokenHash     CHAR(64)     NOT NULL,
    CreatedAt     BIGINT       NOT NULL,
    ExpiresAt     BIGINT       NOT NULL,
    ConsumedAt    BIGINT       NULL,
    InvalidatedAt BIGINT       NULL,
    UNIQUE KEY uk_EmailVerificationToken_TokenHash (TokenHash),
    KEY idx_EmailVerificationToken_UserCreated (UserId, CreatedAt)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
