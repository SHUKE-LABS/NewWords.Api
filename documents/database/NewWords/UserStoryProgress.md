# Database: NewWords Table: UserStoryProgress

How far a user's words in one learning language have been used for stories. No
row, or 0, means that none have been used. Stories from custom words do not change it.

 Field                 | Type        | Null | Default | Comment
-----------------------|-------------|------|---------|---------
 UserId                | int         | NO   |         | Foreign key to `Users`, `ON DELETE CASCADE`
 LearningLanguage      | varchar(20) | NO   |         | Language of the words, collation `utf8mb4_0900_ai_ci` as in `Users`
 LastStoryGenerationAt | bigint      | NO   |         | Unix seconds; words added after this time are unused

The value is saved before generation starts, so two runs cannot use the same
words, and moved back if some words did not get a story.

## Indexes:

 Key_name | Column_name      | Seq_in_index | Non_unique | Index_type | Visible
----------|------------------|--------------|------------|------------|---------
 PRIMARY  | UserId           |            1 |          0 | BTREE      | YES
 PRIMARY  | LearningLanguage |            2 |          0 | BTREE      | YES
