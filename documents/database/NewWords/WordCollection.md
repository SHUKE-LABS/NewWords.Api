# Database: NewWords Table: WordCollection

 Field      | Type         | Null | Default | Comment
------------|--------------|------|---------|---------
 Id         | bigint       | NO   |         |
 WordText   | varchar(255) | NO   |         | Normalized (lower-case) word, collation `utf8mb4_0900_as_cs`
 QueryCount | bigint       | NO   |         |
 CreatedAt  | bigint       | NO   |         |
 UpdatedAt  | bigint       | YES  |         |
 DeletedAt  | bigint       | YES  |         |

Rows carry no language. The collation compares accents, case and kana size, so `schon` and `schön`,
or `びょういん` and `びよういん`, are separate rows. It comes from
`migration_scripts/21_word_collection_accent_sensitive.sql`.

## Indexes: 

 Key_name                   | Column_name | Seq_in_index | Non_unique | Index_type | Visible
----------------------------|-------------|--------------|------------|------------|---------
 PRIMARY                    | Id          |            1 |          0 | BTREE      | YES
 UQ_WordCollection_WordText | WordText    |            1 |          0 | BTREE      | YES
