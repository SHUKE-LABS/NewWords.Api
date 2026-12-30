# Database: NewWords Table: UserEntitlements

Server-side subscription entitlement, one row per user (issue #37). A user is premium iff
`PremiumExpiresAt` is non-null and greater than the current unix time. `Store`,
`OriginalTransactionId`, and `ProductId` are populated by store-receipt verification when
available; manual grants and legacy rows may leave them null.

A verified purchase replaces the row only when it expires later. Exception: a Google Play purchase
also replaces a `playstore` row that holds the same purchase, or the purchase it is linked to after a
plan change, when it expires earlier, because Google returns the live state. For a manual grant, set
`Store`, `OriginalTransactionId` and `ProductId` to null; otherwise the next Google Play verification
can shorten it.

 Field                 | Type        | Null | Default | Comment
-----------------------|-------------|------|---------|---------
 Id                    | bigint      | NO   |         | Primary key, auto-increment
 UserId                | int         | NO   |         | Owning user (unique)
 PremiumExpiresAt      | bigint      | YES  | NULL    | Unix seconds; premium iff non-null and > now
 Store                 | varchar(32) | YES  | NULL    | Granting store (e.g. appstore, playstore)
 OriginalTransactionId | varchar(255)| YES  | NULL    | Store transaction id for renewal/refund correlation; for playstore, the SHA-256 (hex) of the purchase token
 ProductId             | varchar(255)| YES  | NULL    | Verified store product id (e.g. premium_monthly or premium_yearly)
 CreatedAt             | bigint      | NO   |         | Unix seconds
 UpdatedAt             | bigint      | NO   |         | Unix seconds

## Indexes:

 Key_name                   | Column_name | Seq_in_index | Non_unique | Index_type | Visible
----------------------------|-------------|--------------|------------|------------|---------
 PRIMARY                    | Id          |            1 |          0 | BTREE      | YES
 UQ_UserEntitlements_UserId | UserId      |            1 |          0 | BTREE      | YES
