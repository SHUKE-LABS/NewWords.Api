USE NewWords;

-- Password-reset links (issue #142). A separate table from EmailVerificationToken, so a verification
-- link can never reset a password. The raw token is never stored; TokenHash is its SHA-256 hex.
-- Safe to run more than once.
CREATE TABLE IF NOT EXISTS PasswordResetToken
(
    Id            BIGINT AUTO_INCREMENT PRIMARY KEY,
    UserId        INT          NOT NULL,
    Email         VARCHAR(200) NOT NULL,
    TokenHash     CHAR(64)     NOT NULL,
    CreatedAt     BIGINT       NOT NULL,
    ExpiresAt     BIGINT       NOT NULL,
    ConsumedAt    BIGINT       NULL,
    InvalidatedAt BIGINT       NULL,
    UNIQUE KEY uk_PasswordResetToken_TokenHash (TokenHash),
    KEY idx_PasswordResetToken_UserCreated (UserId, CreatedAt)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
