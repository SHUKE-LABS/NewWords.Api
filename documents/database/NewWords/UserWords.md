# Database: NewWords Table: UserWords

 Field             | Type   | Null | Default | Comment
-------------------|--------|------|---------|---------
 Id                | bigint | NO   |         |
 UserId            | int    | NO   |         |
 WordCollectionId  | bigint | NO   |         |
 WordExplanationId | bigint | NO   |         | The user's chosen explanation
 Status            | int    | NO   | 0       | Not used by the review loop
 CreatedAt         | bigint | NO   |         | Unix seconds, when the word was added
 UpdatedAt         | bigint | NO   | 0       | Unix seconds, last add or explanation switch
 ReviewLevel       | int    | NO   | 0       | Review ladder step, 0 to 5
 SeenCount         | int    | NO   | 0       | Number of grades given
 NextDueDate       | int    | NO   | 0       | User-local date, yyyyMMdd; 0 = not scheduled, so due at once
 LastGradedDate    | int    | YES  |         | User-local date, yyyyMMdd; null until first graded

The last four columns come from `migration_scripts/20_user_word_review.sql`, which also schedules
existing words: newest first, 5 a day per user, from the UTC date it runs. Afterwards only a grade
changes them; adding a word again or switching its explanation does not.

## Indexes: 

 Key_name                              | Column_name       | Seq_in_index | Non_unique | Index_type | Visible
---------------------------------------|-------------------|--------------|------------|------------|---------
 PRIMARY                               | Id                |            1 |          0 | BTREE      | YES
 UQ_UserWords_UserId_WordExplanationId | UserId            |            1 |          0 | BTREE      | YES
 UQ_UserWords_UserId_WordExplanationId | WordExplanationId |            2 |          0 | BTREE      | YES
 UserWords_ibfk_2                      | WordExplanationId |            1 |          1 | BTREE      | YES
