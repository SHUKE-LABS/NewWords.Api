USE NewWords;

-- Story progress per user and learning language (issue #132). It replaces Users.LastStoryGenerationAt,
-- which stays because the previous app version still uses it until the restart.
-- LearningLanguage must have the collation of Users.CurrentLearningLanguage, since the two are compared.
-- Safe to run more than once.

CREATE TABLE IF NOT EXISTS UserStoryProgress (
    UserId                INT         NOT NULL,
    LearningLanguage      VARCHAR(20) NOT NULL,
    LastStoryGenerationAt BIGINT      NOT NULL,
    PRIMARY KEY (UserId, LearningLanguage),
    CONSTRAINT FK_UserStoryProgress_Users FOREIGN KEY (UserId) REFERENCES Users (Id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- One row per user and language: when the newest word used in a story was added. Stories from custom
-- words have no StoryWords rows. A word added again after its story counts as new. WordCollection has
-- no language, so a story in another language is ignored if the user already had the word in that language.
INSERT INTO UserStoryProgress (UserId, LearningLanguage, LastStoryGenerationAt)
SELECT uw.UserId, we.LearningLanguage, MAX(uw.CreatedAt)
FROM UserWords AS uw
INNER JOIN Users AS u ON u.Id = uw.UserId
INNER JOIN WordExplanations AS we ON we.Id = uw.WordExplanationId
INNER JOIN StoryWords AS sw ON sw.WordCollectionId = we.WordCollectionId
INNER JOIN Stories AS s ON s.Id = sw.StoryId AND s.UserId = uw.UserId AND s.CreatedAt >= uw.CreatedAt
LEFT JOIN UserStoryProgress AS existing
    ON existing.UserId = uw.UserId AND existing.LearningLanguage = we.LearningLanguage
WHERE existing.UserId IS NULL
  AND (s.LearningLanguage = we.LearningLanguage
       OR NOT EXISTS (
           SELECT 1
           FROM UserWords AS other
           INNER JOIN WordExplanations AS otherWe ON otherWe.Id = other.WordExplanationId
           WHERE other.UserId = uw.UserId
             AND other.CreatedAt <= s.CreatedAt
             AND otherWe.WordCollectionId = we.WordCollectionId
             AND otherWe.LearningLanguage = s.LearningLanguage))
GROUP BY uw.UserId, we.LearningLanguage;

SELECT 'UserStoryProgress is present and seeded from existing stories' AS Status;
