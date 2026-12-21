USE NewWords;

-- External identities are unique per provider/subject. RefreshToken is nullable so a future
-- provider (Apple, issue #65) can store a revocable token without making Google rows carry one.
CREATE TABLE IF NOT EXISTS UserExternalLogin
(
    Id              BIGINT AUTO_INCREMENT PRIMARY KEY,
    UserId          INT          NOT NULL,
    Provider        VARCHAR(20)  NOT NULL,
    ProviderSubject VARCHAR(255) NOT NULL,
    CreatedAt       BIGINT       NOT NULL,
    RefreshToken    VARCHAR(512) NULL,
    UNIQUE KEY UQ_UserExternalLogin_ProviderSubject (Provider, ProviderSubject),
    KEY IX_UserExternalLogin_UserId (UserId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
