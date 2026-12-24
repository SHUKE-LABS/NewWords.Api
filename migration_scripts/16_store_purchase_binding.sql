USE NewWords;

-- A verified store purchase identity may belong to one NewWords account only.
-- Existing UserEntitlements rows are manual grants and do not need a backfill.
-- This migration is safe to run more than once.

CREATE TABLE IF NOT EXISTS StorePurchaseBinding (
    Id                    BIGINT       NOT NULL AUTO_INCREMENT,
    Store                 VARCHAR(32)  NOT NULL,
    OriginalTransactionId VARCHAR(255) NOT NULL,
    UserId                INT          NOT NULL,
    CreatedAt             BIGINT       NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UQ_StorePurchaseBinding_Store_OriginalTransactionId
        (Store, OriginalTransactionId),
    KEY IX_StorePurchaseBinding_UserId (UserId)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

SET @uq_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'StorePurchaseBinding'
      AND INDEX_NAME = 'UQ_StorePurchaseBinding_Store_OriginalTransactionId'
);

SET @add_uq_sql = IF(
    @uq_exists = 0,
    'ALTER TABLE StorePurchaseBinding ADD UNIQUE INDEX UQ_StorePurchaseBinding_Store_OriginalTransactionId (Store, OriginalTransactionId)',
    'SELECT 1'
);

PREPARE stmt FROM @add_uq_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SET @user_index_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'StorePurchaseBinding'
      AND INDEX_NAME = 'IX_StorePurchaseBinding_UserId'
);

SET @add_user_index_sql = IF(
    @user_index_exists = 0,
    'ALTER TABLE StorePurchaseBinding ADD INDEX IX_StorePurchaseBinding_UserId (UserId)',
    'SELECT 1'
);

PREPARE stmt FROM @add_user_index_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SELECT IF(@uq_exists = 0,
    'Added unique index UQ_StorePurchaseBinding_Store_OriginalTransactionId',
    'Unique index UQ_StorePurchaseBinding_Store_OriginalTransactionId already exists') AS UniqueIndex_Status;
