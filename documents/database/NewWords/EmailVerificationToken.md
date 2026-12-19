# Database: NewWords Table: EmailVerificationToken

Field         | Type         | Null | Default | Comment
--------------|--------------|------|---------|---------
Id            | bigint       | NO   |         | Auto-increment primary key
UserId        | int          | NO   |         | Account that requested the token
Email         | varchar(200) | NO   |         | Normalized email captured when the token was issued
TokenHash     | char(64)     | NO   |         | SHA-256 hex; the raw token is never stored
CreatedAt     | bigint       | NO   |         | Unix timestamp
ExpiresAt     | bigint       | NO   |         | Unix timestamp, 24 hours after creation
ConsumedAt    | bigint       | YES  |         | Unix timestamp after successful verification
InvalidatedAt | bigint       | YES  |         | Reserved for email changes

## Indexes

Key_name                               | Column_name | Seq_in_index | Non_unique | Index_type | Visible
---------------------------------------|-------------|--------------|------------|------------|---------
PRIMARY                                | Id          |            1 |          0 | BTREE      | YES
uk_EmailVerificationToken_TokenHash    | TokenHash   |            1 |          0 | BTREE      | YES
idx_EmailVerificationToken_UserCreated | UserId      |            1 |          1 | BTREE      | YES
idx_EmailVerificationToken_UserCreated | CreatedAt   |            2 |          1 | BTREE      | YES
