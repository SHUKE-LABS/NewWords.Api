USE NewWords;

-- Store the verified product ID so the API can distinguish monthly and yearly premium.
-- Existing manual grants and legacy rows remain NULL. This migration is idempotent.
SET @product_id_exists = (
    SELECT COUNT(*)
    FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'UserEntitlements'
      AND COLUMN_NAME = 'ProductId'
);

SET @add_product_id_sql = IF(
    @product_id_exists = 0,
    'ALTER TABLE UserEntitlements ADD COLUMN ProductId VARCHAR(255) NULL AFTER OriginalTransactionId',
    'SELECT 1'
);

PREPARE stmt FROM @add_product_id_sql;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

SELECT IF(@product_id_exists = 0,
    'Added UserEntitlements.ProductId',
    'UserEntitlements.ProductId already exists') AS Step1_Status;
