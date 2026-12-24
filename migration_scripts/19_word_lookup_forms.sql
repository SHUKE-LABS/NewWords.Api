USE NewWords;

-- Remember which canonical word the model resolved a looked-up form to, per language pair.
-- Form uses a binary collation so forms that differ only by accent never share a mapping.
-- No backfill: rows are written as users look words up. Safe to run more than once.

CREATE TABLE IF NOT EXISTS WordLookupForm (
    Id                  BIGINT       NOT NULL AUTO_INCREMENT,
    Form                VARCHAR(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    LearningLanguage    VARCHAR(20)  NOT NULL,
    ExplanationLanguage VARCHAR(20)  NOT NULL,
    WordCollectionId    BIGINT       NOT NULL,
    CreatedAt           BIGINT       NOT NULL,
    UpdatedAt           BIGINT       NOT NULL,
    PRIMARY KEY (Id),
    UNIQUE KEY UQ_WordLookupForm_Form_Languages
        (Form, LearningLanguage, ExplanationLanguage)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

SELECT 'WordLookupForm is present' AS Status;
