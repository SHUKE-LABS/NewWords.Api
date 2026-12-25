# Database: NewWords Table: StorePurchaseBinding

The account that first successfully verifies a store purchase identity. A
`Store` + `OriginalTransactionId` pair belongs to one account; re-verification
by that account is allowed, while another account is rejected. Existing manual
entitlements do not require a binding backfill.

 Field                 | Type        | Null | Default | Comment
-----------------------|-------------|------|---------|---------
 Id                    | bigint      | NO   |         | Primary key, auto-increment
 Store                 | varchar(32) | NO   |         | Store namespace: `appstore` or `playstore`
 OriginalTransactionId | varchar(255)| NO   |         | Store purchase identity; for `playstore`, the SHA-256 (hex) of the purchase token
 UserId                | int         | NO   |         | Owning user
 CreatedAt             | bigint      | NO   |         | Unix seconds

## Indexes:

 Key_name                                             | Column_name          | Seq_in_index | Non_unique | Index_type | Visible
------------------------------------------------------|----------------------|--------------|------------|------------|---------
 PRIMARY                                              | Id                   |            1 |          0 | BTREE      | YES
 UQ_StorePurchaseBinding_Store_OriginalTransactionId | Store                |            1 |          0 | BTREE      | YES
 UQ_StorePurchaseBinding_Store_OriginalTransactionId | OriginalTransactionId|            2 |          0 | BTREE      | YES
 IX_StorePurchaseBinding_UserId                       | UserId               |            1 |          1 | BTREE      | YES
