# Database: NewWords Table: WordLookupForm

A looked-up form that the model corrected to another word, for one language
pair. Later lookups of the form use the canonical word's explanation without
calling the AI. A mapping is ignored, and replaced after the next generation,
when its word is soft-deleted or has no explanation for the pair.

 Field               | Type         | Null | Default | Comment
---------------------|--------------|------|---------|---------
 Id                  | bigint       | NO   |         | Primary key, auto-increment
 Form                | varchar(255) | NO   |         | Normalized looked-up text, collation `utf8mb4_bin`
 LearningLanguage    | varchar(20)  | NO   |         | Learning language code
 ExplanationLanguage | varchar(20)  | NO   |         | Explanation language code
 WordCollectionId    | bigint       | NO   |         | The canonical word
 CreatedAt           | bigint       | NO   |         | Unix seconds
 UpdatedAt           | bigint       | NO   |         | Unix seconds

## Indexes:

 Key_name                         | Column_name         | Seq_in_index | Non_unique | Index_type | Visible
----------------------------------|---------------------|--------------|------------|------------|---------
 PRIMARY                          | Id                  |            1 |          0 | BTREE      | YES
 UQ_WordLookupForm_Form_Languages | Form                |            1 |          0 | BTREE      | YES
 UQ_WordLookupForm_Form_Languages | LearningLanguage    |            2 |          0 | BTREE      | YES
 UQ_WordLookupForm_Form_Languages | ExplanationLanguage |            3 |          0 | BTREE      | YES
