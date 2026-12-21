# Database: NewWords Table: UserExternalLogin

 Field           | Type         | Null | Default | Comment
-----------------|--------------|------|---------|---------
 Id              | bigint       | NO   |         | Auto-increment primary key
 UserId          | int          | NO   |         | Linked Users.Id
 Provider        | varchar(20)  | NO   |         | Provider name, currently google or apple
 ProviderSubject | varchar(255) | NO   |         | Provider identity subject
 CreatedAt       | bigint       | NO   |         | Unix timestamp
 RefreshToken    | varchar(512) | YES  | NULL    | Apple refresh token, revoked on account deletion

## Indexes

 Key_name                             | Column_name     | Seq_in_index | Non_unique | Index_type | Visible
--------------------------------------|-----------------|--------------|------------|------------|---------
 PRIMARY                              | Id              |            1 |          0 | BTREE      | YES
 UQ_UserExternalLogin_ProviderSubject | Provider        |            1 |          0 | BTREE      | YES
 UQ_UserExternalLogin_ProviderSubject | ProviderSubject |            2 |          0 | BTREE      | YES
 IX_UserExternalLogin_UserId          | UserId          |            1 |          1 | BTREE      | YES
