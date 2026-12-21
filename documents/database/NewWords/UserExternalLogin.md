# Database: NewWords Table: UserExternalLogin

| Field | Type | Null | Default | Comment |
|---|---|---:|---|---|
| Id | bigint | NO |  | Primary key |
| UserId | int | NO |  | Linked `Users.Id` |
| Provider | varchar(20) | NO |  | Provider name, currently `google` |
| ProviderSubject | varchar(255) | NO |  | Provider identity subject |
| CreatedAt | bigint | NO |  | Unix timestamp |
| RefreshToken | varchar(512) | YES | NULL | Reserved for provider revocation, used by #65 |

## Indexes

| Key name | Columns | Unique |
|---|---|---:|
| PRIMARY | Id | YES |
| UQ_UserExternalLogin_ProviderSubject | Provider, ProviderSubject | YES |
| IX_UserExternalLogin_UserId | UserId | NO |
