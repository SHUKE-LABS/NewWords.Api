# Database: NewWords Table: Users

 Field                   | Type         | Null | Default | Comment
-------------------------|--------------|------|---------|---------
 Id                      | int          | NO   |         |
 Email                   | varchar(200) | NO   |         |
 EmailVerified           | tinyint      | NO   | 0       | 1 after the account's email is verified
 Gravatar                | varchar(255) | YES  |         |
 Salt                    | varchar(64)  | NO   |         |
 PasswordHash            | varchar(200) | NO   |         |
 SessionVersion          | int          | NO   | 0       | Raising it ends all JWT sessions of the user
 NativeLanguage          | varchar(20)  | NO   |         |
 CurrentLearningLanguage | varchar(20)  | NO   |         |
 LanguageSetupCompleted  | tinyint(1)   | NO   | 1       | Whether the user explicitly completed language setup
 CreatedAt               | bigint       | NO   |         |
 UpdatedAt               | bigint       | YES  |         |
 DeletedAt               | bigint       | YES  |         |

## Indexes: 

 Key_name | Column_name | Seq_in_index | Non_unique | Index_type | Visible
----------|-------------|--------------|------------|------------|---------
 PRIMARY  | Id          |            1 |          0 | BTREE      | YES
 Email    | Email       |            1 |          0 | BTREE      | YES
