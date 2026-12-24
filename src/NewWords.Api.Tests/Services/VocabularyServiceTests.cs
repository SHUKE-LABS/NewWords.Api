using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Xunit;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using NewWords.Api.Constants;
using Api.Framework;
using LLM;
using LLM.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NewWords.Api.Repositories;
using SqlSugar;
using System.Collections.Generic;

namespace NewWords.Api.Tests.Services
{
    public class VocabularyServiceTests
    {
        private readonly Mock<IRepositoryBase<WordCollection>> _wordCollectionRepoMock = new();
        private readonly Mock<IRepositoryBase<WordExplanation>> _wordExplanationRepoMock = new();
        private readonly Mock<IRepositoryBase<WordLookupForm>> _wordLookupFormRepoMock = new();
        private readonly Mock<IUserWordRepository> _userWordRepoMock = new();
        private readonly Mock<ILanguageService> _languageServiceMock = new();
        private readonly Mock<IConfigurationService> _configServiceMock = new();
        private readonly Mock<ILogger<VocabularyService>> _loggerMock = new();
        private readonly Mock<ISqlSugarClient> _dbMock = new();
        private readonly Mock<ITenant> _tenantMock = new();
        private readonly Mock<IEntitlementService> _entitlementServiceMock = new();
        private readonly Mock<IWordLookupRateLimiter> _lookupRateLimiterMock = new();

        public VocabularyServiceTests()
        {
            // Wire the transaction seam: TransactionHelper.ExecuteInTransactionAsync
            // calls db.AsTenant().BeginTranAsync()/CommitTranAsync()/RollbackTranAsync().
            _dbMock.Setup(d => d.AsTenant()).Returns(_tenantMock.Object);
            _tenantMock.Setup(t => t.BeginTranAsync()).Returns(Task.CompletedTask);
            _tenantMock.Setup(t => t.CommitTranAsync()).Returns(Task.CompletedTask);
            _tenantMock.Setup(t => t.RollbackTranAsync()).Returns(Task.CompletedTask);

            // Default entitlement posture: free user, generous cap. Individual cap tests override
            // these. Without a positive FreeWordCap the default mock returns 0 and the gate would
            // block every add (0 >= 0), breaking the unrelated add-word tests.
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(EntitlementConstants.DefaultFreeWordCap);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(It.IsAny<int>())).ReturnsAsync(false);

            // Default posture: the user owns no explanation of the word.
            _userWordRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), null, true))
                .ReturnsAsync([]);

            // Default lookup rate-limiter posture: allow lookups.
            _lookupRateLimiterMock.Setup(r => r.TryAcquire(It.IsAny<int>())).Returns(true);
        }

        private VocabularyService CreateService(IWordLookupRateLimiter? rateLimiter = null) => new(
            _dbMock.Object,
            _languageServiceMock.Object,
            _configServiceMock.Object,
            _loggerMock.Object,
            _wordCollectionRepoMock.Object,
            _wordExplanationRepoMock.Object,
            _wordLookupFormRepoMock.Object,
            _userWordRepoMock.Object,
            _entitlementServiceMock.Object,
            rateLimiter ?? _lookupRateLimiterMock.Object,
            Mock.Of<IWordAddRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())),
            TimeProvider.System
        );

        [Fact]
        public async Task GetAllExplanationsForWordAsync_ReturnsDefaultFromRequestedLanguagePair()
        {
            const int userId = 7;
            const long wordCollectionId = 5;
            var explanations = new List<WordExplanation>
            {
                new()
                {
                    Id = 101,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "en",
                    CreatedAt = 1,
                    MarkdownExplanation = "English explanation"
                },
                new()
                {
                    Id = 201,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "zh-CN",
                    CreatedAt = 2,
                    MarkdownExplanation = "Chinese explanation"
                }
            };
            var userWords = new List<UserWord>
            {
                new() { UserId = userId, WordCollectionId = wordCollectionId, WordExplanationId = 101 },
                new() { UserId = userId, WordCollectionId = wordCollectionId, WordExplanationId = 201 }
            };

            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _, bool _) =>
                    explanations.Where(predicate.Compile()).ToList());
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> predicate, string? _) =>
                    userWords.FirstOrDefault(predicate.Compile()));

            var service = CreateService();

            var englishResult = await service.GetAllExplanationsForWordAsync(
                userId, wordCollectionId, "en", "en");
            var chineseResult = await service.GetAllExplanationsForWordAsync(
                userId, wordCollectionId, "en", "zh-CN");

            englishResult.UserDefaultExplanationId.Should().Be(101);
            chineseResult.UserDefaultExplanationId.Should().Be(201);
        }

        [Fact]
        public async Task SwitchUserDefaultExplanationAsync_UpdatesOnlyRequestedLanguagePair()
        {
            const int userId = 7;
            const long wordCollectionId = 5;
            var explanations = new List<WordExplanation>
            {
                new()
                {
                    Id = 101,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "en"
                },
                new()
                {
                    Id = 201,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "zh-CN"
                },
                new()
                {
                    Id = 202,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "zh-CN"
                }
            };
            var englishUserWord = new UserWord
            {
                Id = 1,
                UserId = userId,
                WordCollectionId = wordCollectionId,
                WordExplanationId = 101
            };
            var chineseUserWord = new UserWord
            {
                Id = 2,
                UserId = userId,
                WordCollectionId = wordCollectionId,
                WordExplanationId = 201
            };
            var userWords = new List<UserWord> { englishUserWord, chineseUserWord };

            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _) =>
                    explanations.FirstOrDefault(predicate.Compile()));
            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _, bool _) =>
                    explanations.Where(predicate.Compile()).ToList());
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> predicate, string? _) =>
                    userWords.FirstOrDefault(predicate.Compile()));

            var service = CreateService();

            await service.SwitchUserDefaultExplanationAsync(userId, wordCollectionId, 202);

            _userWordRepoMock.Verify(r => r.SwitchExplanationAsync(chineseUserWord.Id, 202, It.IsAny<long>()), Times.Once);
            _userWordRepoMock.Verify(r => r.SwitchExplanationAsync(englishUserWord.Id, It.IsAny<long>(), It.IsAny<long>()), Times.Never);
        }

        [Fact]
        public async Task GetAllExplanationsForWordAsync_ReturnsNullDefaultWhenLanguagePairIsNotSaved()
        {
            const int userId = 7;
            const long wordCollectionId = 5;
            var explanations = new List<WordExplanation>
            {
                new()
                {
                    Id = 101,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "en",
                    MarkdownExplanation = "English explanation"
                }
            };
            var userWords = new List<UserWord>
            {
                new() { UserId = userId, WordCollectionId = wordCollectionId, WordExplanationId = 101 }
            };

            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _, bool _) =>
                    explanations.Where(predicate.Compile()).ToList());
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> predicate, string? _) =>
                    userWords.FirstOrDefault(predicate.Compile()));

            var service = CreateService();

            var result = await service.GetAllExplanationsForWordAsync(
                userId, wordCollectionId, "en", "zh-CN");

            result.UserDefaultExplanationId.Should().BeNull();
            _userWordRepoMock.Verify(r => r.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task SwitchUserDefaultExplanationAsync_ThrowsWhenLanguagePairIsNotSaved()
        {
            const int userId = 7;
            const long wordCollectionId = 5;
            var newExplanation = new WordExplanation
            {
                Id = 202,
                WordCollectionId = wordCollectionId,
                LearningLanguage = "en",
                ExplanationLanguage = "zh-CN"
            };
            var explanations = new List<WordExplanation>
            {
                new()
                {
                    Id = 101,
                    WordCollectionId = wordCollectionId,
                    LearningLanguage = "en",
                    ExplanationLanguage = "en"
                },
                newExplanation
            };
            var userWords = new List<UserWord>
            {
                new() { UserId = userId, WordCollectionId = wordCollectionId, WordExplanationId = 101 }
            };

            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _) =>
                    explanations.FirstOrDefault(predicate.Compile()));
            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> predicate, string? _, bool _) =>
                    explanations.Where(predicate.Compile()).ToList());
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> predicate, string? _) =>
                    userWords.FirstOrDefault(predicate.Compile()));

            var service = CreateService();

            var act = () => service.SwitchUserDefaultExplanationAsync(userId, wordCollectionId, 202);

            await act.Should().ThrowAsync<BusinessException>()
                .WithMessage("User word not found");
            _userWordRepoMock.Verify(r => r.UpdateAsync(It.IsAny<UserWord>()), Times.Never);
        }

        // ---- EnsureCanonicalWordAsync (direct calls; formerly reflection) ----

        [Fact]
        public async Task EnsureCanonicalWordAsync_NoAction_WhenWordExists()
        {
            // Arrange
            var correctEntry = new WordCollection { Id = 2, WordText = "apple", DeletedAt = null };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(It.IsAny<Expression<Func<WordCollection, bool>>>(), null))
                .ReturnsAsync(correctEntry);

            var service = CreateService();

            // Act
            var result = await service.EnsureCanonicalWordAsync("apple");

            // Assert
            result.Should().Be(correctEntry.Id);
            _wordCollectionRepoMock.Verify(r => r.UpdateAsync(It.IsAny<WordCollection>()), Times.Never);
        }

        // ---- AddUserWordAsync (service-level coverage of the core add-word flow) ----

        private void SetupLanguageNames()
        {
            _configServiceMock.Setup(c => c.GetLanguageName("en")).Returns("English");
            _configServiceMock.Setup(c => c.GetLanguageName("zh")).Returns("Chinese");
        }

        [Fact]
        public async Task AddUserWordAsync_LocalExplanationHit_SkipsLlm_AndCreatesUserWord()
        {
            // Arrange: word + explanation already in the local store, no user word yet.
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple** cached",
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert
            result.Id.Should().Be(100);
            result.MarkdownExplanation.Should().Be("**apple** cached");
            result.CreatedAt.Should().BeGreaterThan(0);
            result.UpdatedAt.Should().Be(result.CreatedAt); // new user word: created == updated
            result.SpeechRanges.Should().BeNull();
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Once);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task AddUserWordAsync_NewWord_AiSuccess_CreatesCollectionExplanationAndUserWord()
        {
            // Arrange: word not local -> AI succeeds -> everything created.
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null); // local lookup + both EnsureCanonical lookups miss
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ReturnsAsync(5L);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**\nA fruit.", ModelName = "prov:model" });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert
            result.Id.Should().Be(100);
            result.WordCollectionId.Should().Be(5);
            result.WordText.Should().Be("apple");
            result.MarkdownExplanation.Should().Be("**apple**\nA fruit.");
            result.ProviderModelName.Should().Be("prov:model");
            result.SpeechRanges.Should().BeEmpty();
            result.AnnotatedMarkdownExplanation.Should().Be("**apple**\nA fruit.");
            result.CreatedAt.Should().BeGreaterThan(0);
            result.UpdatedAt.Should().Be(result.CreatedAt);
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()), Times.Once);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Once);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Once);
        }

        [Fact]
        public async Task AddUserWordAsync_AnnotatedMarkdown_PersistsCleanTextAndSpeechRanges()
        {
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ReturnsAsync(5L);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("pain", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult
                {
                    IsSuccess = true,
                    Markdown = "**pain**\nFrench pain means bread. English pain means suffering.",
                    AnnotatedMarkdown = "**[[target:pain]]**\nFrench [[target:pain]] means bread. English pain means suffering.",
                    ModelName = "prov:model"
                });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);

            var service = CreateService();

            var result = await service.AddUserWordAsync(1, "pain", "en", "zh");

            result.MarkdownExplanation.Should().Be("**pain**\nFrench pain means bread. English pain means suffering.");
            result.AnnotatedMarkdownExplanation.Should().Be(
                "**[[target:pain]]**\nFrench [[target:pain]] means bread. English pain means suffering.");
            result.SpeechRanges.Should().NotBeNull();
            result.SpeechRanges!.Select(range => (range.Start, range.End))
                .Should()
                .Equal((2, 6), (16, 20));
        }

        [Fact]
        public async Task LookupWordAsync_CachedAnnotatedExplanation_RehydratesCleanTextAndRanges()
        {
            SetupLanguageNames();
            var cached = new WordExplanation
            {
                Id = 100,
                WordCollectionId = 5,
                WordText = "pain",
                LearningLanguage = "en",
                ExplanationLanguage = "zh",
                MarkdownExplanation = "stale value",
                AnnotatedMarkdownExplanation = "French [[target:pain]] means bread."
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(new WordCollection { Id = 5, WordText = "pain" });
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(cached);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);

            var service = CreateService();

            var result = await service.LookupWordAsync(1, "pain", "en", "zh");

            result.Explanation.MarkdownExplanation.Should().Be("French pain means bread.");
            result.Explanation.SpeechRanges.Should().ContainSingle();
            var cachedRange = result.Explanation.SpeechRanges!.Single();
            cachedRange.Start.Should().Be(7);
            cachedRange.End.Should().Be(11);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task DelUserWordAsync_RemovesOnlyTheUsersLink()
        {
            var userWord = new UserWord { UserId = 1, WordExplanationId = 7 };
            _userWordRepoMock
                .Setup(r => r.GetFirstOrDefaultAsync(It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(userWord);

            await CreateService().DelUserWordAsync(1, 7);

            _userWordRepoMock.Verify(r => r.DeleteAsync(userWord), Times.Once);
            _wordExplanationRepoMock.VerifyNoOtherCalls();
            _wordCollectionRepoMock.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task GetUserWordsAsync_ProjectRead_RehydratesPrivateSource()
        {
            using var db = new SqlSugarScope(new ConnectionConfig
            {
                ConnectionString = "Data Source=:memory:",
                DbType = DbType.Sqlite,
                IsAutoCloseConnection = false,
                InitKeyType = InitKeyType.Attribute
            });
            db.Ado.ExecuteCommand("""
                CREATE TABLE WordExplanations (
                    Id INTEGER PRIMARY KEY,
                    WordCollectionId INTEGER NOT NULL,
                    WordText TEXT NOT NULL,
                    LearningLanguage TEXT NOT NULL,
                    ExplanationLanguage TEXT NOT NULL,
                    MarkdownExplanation TEXT NOT NULL,
                    AnnotatedMarkdownExplanation TEXT NULL,
                    Pronunciation TEXT NULL,
                    Definitions TEXT NULL,
                    Examples TEXT NULL,
                    CreatedAt INTEGER NOT NULL,
                    ProviderModelName TEXT NULL
                )
                """);
            db.Ado.ExecuteCommand("""
                CREATE TABLE UserWords (
                    Id INTEGER PRIMARY KEY,
                    UserId INTEGER NOT NULL,
                    WordCollectionId INTEGER NOT NULL,
                    WordExplanationId INTEGER NOT NULL,
                    Status INTEGER NOT NULL,
                    CreatedAt INTEGER NOT NULL,
                    UpdatedAt INTEGER NOT NULL,
                    ReviewLevel INTEGER NOT NULL DEFAULT 0,
                    SeenCount INTEGER NOT NULL DEFAULT 0,
                    NextDueDate INTEGER NOT NULL DEFAULT 0,
                    LastGradedDate INTEGER NULL
                )
                """);
            db.Ado.ExecuteCommand("""
                INSERT INTO WordExplanations
                    (Id, WordCollectionId, WordText, LearningLanguage, ExplanationLanguage,
                     MarkdownExplanation, AnnotatedMarkdownExplanation, CreatedAt)
                VALUES
                    (100, 5, 'pain', 'en', 'zh', 'stale value',
                     'French [[target:pain]] means bread.', 1)
                """);
            db.Ado.ExecuteCommand("""
                INSERT INTO UserWords
                    (Id, UserId, WordCollectionId, WordExplanationId, Status, CreatedAt, UpdatedAt)
                VALUES (1, 1, 5, 100, 0, 1, 1)
                """);

            var service = new VocabularyService(
                db,
                _languageServiceMock.Object,
                _configServiceMock.Object,
                _loggerMock.Object,
                _wordCollectionRepoMock.Object,
                _wordExplanationRepoMock.Object,
                _wordLookupFormRepoMock.Object,
                _userWordRepoMock.Object,
                _entitlementServiceMock.Object,
                _lookupRateLimiterMock.Object,
                Mock.Of<IWordAddRateLimiter>(limiter => limiter.TryAcquire(It.IsAny<int>())),
                TimeProvider.System);

            var result = await service.GetUserWordsAsync(1, 10, 1);

            result.DataList.Should().ContainSingle();
            var word = result.DataList.Single();
            word.MarkdownExplanation.Should().Be("French pain means bread.");
            word.SpeechRanges.Should().ContainSingle();
            var projectedRange = word.SpeechRanges!.Single();
            projectedRange.Start.Should().Be(7);
            projectedRange.End.Should().Be(11);
        }

        [Fact]
        public async Task GetUserWordsAsync_PagesWordsFromTheSameSecondByHighestUserWordId()
        {
            using var database = new ReviewTestDatabase();
            // No scan or sort by explanation ID gives the expected order of the ties.
            var explanations = new[] { "oldest", "tie-2", "tie-3", "tie-1", "newest" }
                .Select(database.AddWord).ToDictionary(explanation => explanation.WordText);
            foreach (var (text, updatedAt) in new[]
                     {
                         ("newest", 300L), ("tie-1", 200L), ("tie-2", 200L), ("tie-3", 200L), ("oldest", 100L)
                     })
            {
                database.Db.Insertable(new UserWord
                {
                    UserId = 1, WordCollectionId = explanations[text].WordCollectionId,
                    WordExplanationId = explanations[text].Id, CreatedAt = 1, UpdatedAt = updatedAt
                }).ExecuteCommand();
            }

            var service = database.CreateVocabularyService();
            var words = new List<string>();
            for (var page = 1; page <= 3; page++)
            {
                words.AddRange((await service.GetUserWordsAsync(1, 2, page)).DataList!.Select(word => word.WordText));
            }

            words.Should().Equal("newest", "tie-3", "tie-2", "tie-1", "oldest");
        }

        [Fact]
        public async Task AddUserWordAsync_AiTypoCorrection_AddsCanonicalWord_AndLeavesTheInputRowUnchanged()
        {
            // Arrange: user types "applw", AI's canonical word is "apple".
            SetupLanguageNames();
            var wrongEntry = new WordCollection { Id = 1, WordText = "applw", DeletedAt = null };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordCollection, bool>> expr, string? _) =>
                    expr.Compile()(wrongEntry) ? wrongEntry : null);
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>())).ReturnsAsync(2L);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("applw", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**\nCorrected.", ModelName = "prov:model" });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "applw", "en", "zh");

            // Assert: the canonical word gets its own row and the explanation.
            wrongEntry.WordText.Should().Be("applw");
            wrongEntry.DeletedAt.Should().BeNull();
            _wordCollectionRepoMock.Verify(r => r.UpdateAsync(It.IsAny<WordCollection>()), Times.Never);
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.Is<WordCollection>(w => w.WordText == "apple")), Times.Once);
            result.WordCollectionId.Should().Be(2);
            result.WordText.Should().Be("apple");
        }

        [Fact]
        public async Task AddUserWordAsync_TotalAiFailure_Throws_AndPersistsNothing()
        {
            // Arrange: not local, every LLM agent fails. Contract (issue #52): the add fails and
            // nothing at all is persisted -- no placeholder explanation, no word collection, no user word.
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new ExplanationResult { IsSuccess = false, ErrorMessage = "boom" });

            var service = CreateService();

            // Act
            var act = async () => await service.AddUserWordAsync(1, "xyzzy", "en", "zh");

            // Assert
            await act.Should().ThrowAsync<BusinessException>();
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.UpdateAsync(It.IsAny<WordExplanation>()), Times.Never);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task AddUserWordAsync_AiThrows_Throws_AndPersistsNothing()
        {
            // Arrange: same contract when the LLM call throws rather than returning a failed result.
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ThrowsAsync(new Exception("all agents down"));

            var service = CreateService();

            // Act
            var act = async () => await service.AddUserWordAsync(1, "xyzzy", "en", "zh");

            // Assert
            await act.Should().ThrowAsync<BusinessException>();
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        // ---- Free-word cap gate (issue #37) ----

        [Fact]
        public async Task AddUserWordAsync_FreeUserAtCap_NewUncachedWord_BlockedBeforeLlm()
        {
            // Arrange: brand-new word (no local collection), free user already at the cap.
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(2);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(false);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(2);

            var service = CreateService();

            // Act
            var act = () => service.AddUserWordAsync(1, "brandnew", "en", "zh");

            // Assert: blocked with the distinct paywall code, before any LLM call or write.
            var ex = await act.Should().ThrowAsync<BusinessException>();
            ex.Which.ErrorCode.Should().Be(EntitlementConstants.FreeWordCapReachedErrorCode);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Fact]
        public async Task AddUserWordAsync_FreeUserAtCap_WordCachedByOthers_BlockedBeforeLlm()
        {
            // Arrange: a Ready explanation cached by other users exists, but this free user at the
            // cap does not own it -> adding it would create a new UserWord -> blocked pre-LLM.
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple** cached",
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null); // user does not own this explanation
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(500);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(false);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(500);

            var service = CreateService();

            var act = () => service.AddUserWordAsync(1, "apple", "en", "zh");

            var ex = await act.Should().ThrowAsync<BusinessException>();
            ex.Which.ErrorCode.Should().Be(EntitlementConstants.FreeWordCapReachedErrorCode);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Fact]
        public async Task AddUserWordAsync_FreeUserAtCap_DifferentLanguagePairOfOwnedHeadword_Blocked()
        {
            // Arrange: user already owns the zh explanation (Id 100) of "apple". They now add the
            // en-explanation pair, which resolves to a DIFFERENT explanation (Id 200) they don't
            // own -> a genuinely new UserWord -> gated. Guards the WordExplanationId-granularity key
            // (a WordCollectionId key would wrongly exempt this).
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var otherPairExplanation = new WordExplanation
            {
                Id = 200, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "en",
                MarkdownExplanation = "**apple** other pair",
            };
            var ownedUserWord = new UserWord { UserId = 1, WordCollectionId = 5, WordExplanationId = 100 };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(otherPairExplanation);
            // Ownership is keyed on WordExplanationId: user owns 100, not the target 200.
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> expr, string? _) =>
                    expr.Compile()(ownedUserWord) ? ownedUserWord : null);
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(500);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(false);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(500);

            var service = CreateService();

            var act = () => service.AddUserWordAsync(1, "apple", "en", "en");

            var ex = await act.Should().ThrowAsync<BusinessException>();
            ex.Which.ErrorCode.Should().Be(EntitlementConstants.FreeWordCapReachedErrorCode);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Fact]
        public async Task AddUserWordAsync_FreeUserAtCap_ReAddingOwnedWord_NotBlocked()
        {
            // Arrange: user already owns the Ready explanation (Id 100). Even at the cap, re-adding
            // an owned word is exempt (no new UserWord) and must proceed.
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple** cached",
            };
            var ownedUserWord = new UserWord { UserId = 1, WordCollectionId = 5, WordExplanationId = 100 };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(ownedUserWord); // user owns it
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(1);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(false);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(999);

            var service = CreateService();

            // Act: no throw; existing user word bumped.
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert
            result.Id.Should().Be(100);
            _userWordRepoMock.Verify(r => r.TouchAsync(ownedUserWord.Id, It.IsAny<long>()), Times.Once);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Fact]
        public async Task AddUserWordAsync_PremiumUserOverCap_NewWord_NotBlocked()
        {
            // Arrange: premium user well over the cap adds a brand-new word -> no cap applies.
            SetupLanguageNames();
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ReturnsAsync(5L);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**\nA fruit.", ModelName = "prov:model" });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(1);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(true);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(999);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert
            result.Id.Should().Be(100);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Once);
        }

        [Fact]
        public async Task AddUserWordAsync_DuplicateKeyOnCollectionInsert_RequeriesExistingId()
        {
            // Arrange: new word, AI succeeds, but the WordCollection insert loses a race
            // (duplicate key). _AddWordCollection must re-query and return the existing id.
            SetupLanguageNames();
            var existing = new WordCollection { Id = 99, WordText = "apple", DeletedAt = null };
            // 1) local lookup miss; 2) headword miss; 3) requery hit.
            _wordCollectionRepoMock.SetupSequence(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null)
                .ReturnsAsync((WordCollection?)null)
                .ReturnsAsync(existing);
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ThrowsAsync(new Exception("duplicate key"));
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**", ModelName = "prov:model" });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>())).ReturnsAsync(true);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert: explanation is attached to the pre-existing collection id from the re-query.
            result.WordCollectionId.Should().Be(99);
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()), Times.Once);
        }

        [Fact]
        public async Task LookupWordAsync_LosesInsertRace_RetriesInANewTransaction_WithoutASecondAiCall()
        {
            // MySQL's repeatable-read snapshot hides the winner's row from the losing transaction:
            // the re-query after the duplicate key misses, and only a new transaction sees the row.
            SetupLanguageNames();
            var transactions = 0;
            _tenantMock.Setup(t => t.BeginTranAsync()).Callback(() => transactions++).Returns(Task.CompletedTask);
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(() => transactions < 2 ? null : new WordCollection { Id = 99, WordText = "apple" });
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ThrowsAsync(new Exception("Duplicate entry 'apple' for key 'UQ_WordCollection_WordText'"));
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(() => transactions < 2
                    ? null
                    : new WordExplanation { Id = 100, WordCollectionId = 99, WordText = "apple", MarkdownExplanation = "**apple**" });
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("applw", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**", ModelName = "prov:model" });

            var result = await CreateService().LookupWordAsync(1, "applw", "en", "zh");

            result.Explanation.Id.Should().Be(100);
            transactions.Should().Be(2);
            _tenantMock.Verify(t => t.RollbackTranAsync(), Times.Once);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }

        [Fact]
        public async Task AddUserWordAsync_ReAddingExistingWord_BumpsUpdatedAt_NoNewRows()
        {
            // Arrange: word + explanation + user word all already exist.
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
            };
            var existingUserWord = new UserWord
            {
                Id = 50, UserId = 1, WordCollectionId = 5, WordExplanationId = 100,
                CreatedAt = 12345, UpdatedAt = 12345,
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(existingUserWord);

            var service = CreateService();

            // Act
            var result = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert
            result.CreatedAt.Should().Be(12345);            // unchanged
            result.UpdatedAt.Should().BeGreaterThan(12345); // bumped to now
            _userWordRepoMock.Verify(r => r.TouchAsync(existingUserWord.Id, result.UpdatedAt), Times.Once);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
            _wordCollectionRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        // ---- RefreshUserWordExplanationAsync ----

        [Fact]
        public async Task RefreshUserWordExplanationAsync_Succeeds_WhenCallerOwnsWord()
        {
            // Arrange
            const int userId = 42;
            var current = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                ProviderModelName = "prov:model-a",
            };
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null))
                .ReturnsAsync(current);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), null))
                .ReturnsAsync(new UserWord { UserId = userId, WordCollectionId = 5, WordExplanationId = 100 });
            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync(new List<WordExplanation> { current });
            _configServiceMock.Setup(c => c.Agents)
                .Returns(new List<Agent> { new() { Provider = "prov", ModelName = "model-b" } });
            _configServiceMock.Setup(c => c.GetLanguageName("en")).Returns("English");
            _configServiceMock.Setup(c => c.GetLanguageName("zh")).Returns("Chinese");
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationResultAsync(
                    It.IsAny<Agent>(), "apple", "English", "Chinese"))
                .ReturnsAsync(new ExplanationResult
                {
                    IsSuccess = true,
                    Markdown = "**pain**\nnew markdown",
                    AnnotatedMarkdown = "**[[target:pain]]**\nnew markdown",
                    ModelName = "prov:model-b"
                });
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(200L);

            var service = CreateService();

            // Act
            var result = await service.RefreshUserWordExplanationAsync(userId, 100);

            // Assert
            result.MarkdownExplanation.Should().Be("**pain**\nnew markdown");
            result.ProviderModelName.Should().Be("prov:model-b");
            result.Id.Should().Be(200L);
            result.SpeechRanges.Should().ContainSingle();
            var refreshRange = result.SpeechRanges!.Single();
            refreshRange.Start.Should().Be(2);
            refreshRange.End.Should().Be(6);
            result.AnnotatedMarkdownExplanation.Should().Be("**[[target:pain]]**\nnew markdown");
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Once);
        }

        [Fact]
        public async Task RefreshUserWordExplanationAsync_Throws_AndDoesNoAiCallOrInsert_WhenCallerDoesNotOwnWord()
        {
            // Arrange
            var current = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                ProviderModelName = "prov:model-a",
            };
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null))
                .ReturnsAsync(current);
            // No matching UserWord for this caller.
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), null))
                .ReturnsAsync((UserWord?)null);

            var service = CreateService();

            // Act
            var act = () => service.RefreshUserWordExplanationAsync(999, 100);

            // Assert
            await act.Should().ThrowAsync<BusinessException>().WithMessage("User word not found");
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationResultAsync(
                It.IsAny<Agent>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
        }

        [Fact]
        public async Task RefreshUserWordExplanationAsync_Throws_WhenAllModelsUsed_ForOwningCaller()
        {
            // Arrange
            const int userId = 42;
            var current = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                ProviderModelName = "prov:model-a",
            };
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null))
                .ReturnsAsync(current);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), null))
                .ReturnsAsync(new UserWord { UserId = userId, WordCollectionId = 5, WordExplanationId = 100 });
            // The only configured model has already produced an explanation for this word.
            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync(new List<WordExplanation> { current });
            _configServiceMock.Setup(c => c.Agents)
                .Returns(new List<Agent> { new() { Provider = "prov", ModelName = "model-a" } });

            var service = CreateService();

            // Act
            var act = () => service.RefreshUserWordExplanationAsync(userId, 100);

            // Assert
            var ex = await act.Should().ThrowAsync<BusinessException>()
                .WithMessage("Every available model has already explained this word.");
            ex.Which.ErrorCode.Should().Be(40901);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationResultAsync(
                It.IsAny<Agent>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
        }

        [Fact]
        public async Task RefreshUserWordExplanationAsync_ThrowsRetryableError_WhenTheUnusedModelFails()
        {
            // Arrange
            const int userId = 42;
            var current = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                ProviderModelName = "prov:model-a",
            };
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null))
                .ReturnsAsync(current);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), null))
                .ReturnsAsync(new UserWord { UserId = userId, WordCollectionId = 5, WordExplanationId = 100 });
            _wordExplanationRepoMock.Setup(r => r.GetListAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), null, true))
                .ReturnsAsync(new List<WordExplanation> { current });
            _configServiceMock.Setup(c => c.Agents).Returns(new List<Agent>
            {
                new() { Provider = "prov", ModelName = "model-a" },
                new() { Provider = "prov", ModelName = "model-b" },
            });
            _configServiceMock.Setup(c => c.GetLanguageName("en")).Returns("English");
            _configServiceMock.Setup(c => c.GetLanguageName("zh")).Returns("Chinese");
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationResultAsync(
                    It.IsAny<Agent>(), "apple", "English", "Chinese"))
                .ReturnsAsync(new ExplanationResult
                {
                    IsSuccess = false,
                    ErrorMessage = "HTTP 401 from https://provider.internal/v1",
                });

            var service = CreateService();

            // Act
            var act = () => service.RefreshUserWordExplanationAsync(userId, 100);

            // Assert: the exact message also proves that no provider detail reaches the client.
            var ex = await act.Should().ThrowAsync<BusinessException>()
                .WithMessage("Could not write a new explanation right now. Please try again.");
            ex.Which.ErrorCode.Should().NotBe(VocabularyConstants.ExplanationModelsExhaustedErrorCode);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationResultAsync(
                It.Is<Agent>(a => a.ModelName == "model-b"), "apple", "English", "Chinese"), Times.Once);
            _languageServiceMock.VerifyNoOtherCalls();
            _wordExplanationRepoMock.Verify(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()), Times.Never);
        }

        // ---- ExtractCanonicalWordFromMarkdown (direct call; formerly reflection) ----

        [Theory]
        [InlineData("**apple**", "apple")]
        [InlineData("**take off** (phrasal verb)", "take off")]
        [InlineData("apple", "apple")]
        [InlineData("Some text **apple**", "apple")]
        [InlineData("", "")]
        [InlineData("**run**\n**walk**", "run")]
        [InlineData("**multi word phrase** - explanation", "multi word phrase")]
        [InlineData("** spaced  phrase  **", "spaced  phrase")]
        [InlineData("**[[target:pain]]**\nFrench pain means bread.", "pain")]
        public void ExtractCanonicalWordFromMarkdown_HandlesVariousCases(string markdown, string expected)
        {
            var service = CreateService();
            var result = service.ExtractCanonicalWordFromMarkdown(markdown);
            result.Should().Be(expected);
        }

        // ---- LookupWordAsync (issue #63) ----

        [Fact]
        public async Task LookupWordAsync_NewWord_PersistsSharedExplanation_WithoutUserWord_ThenAddReusesWithoutSecondLlmCall()
        {
            // Arrange: stateful in-memory backing lists so Lookup -> Add exercises real cache reuse.
            SetupLanguageNames();
            var collections = new List<WordCollection>();
            var explanations = new List<WordExplanation>();
            var userWords = new List<UserWord>();
            long nextCollectionId = 1;
            long nextExplanationId = 1;

            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordCollection, bool>> expr, string? _) =>
                    collections.FirstOrDefault(expr.Compile()));
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ReturnsAsync((WordCollection wc) =>
                {
                    wc.Id = nextCollectionId++;
                    collections.Add(wc);
                    return wc.Id;
                });

            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> expr, string? _) =>
                    explanations.FirstOrDefault(expr.Compile()));
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync((WordExplanation we) =>
                {
                    we.Id = nextExplanationId++;
                    explanations.Add(we);
                    return we.Id;
                });

            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> expr, string? _) =>
                    userWords.FirstOrDefault(expr.Compile()));
            _userWordRepoMock.Setup(r => r.InsertAsync(It.IsAny<UserWord>()))
                .ReturnsAsync((UserWord uw) =>
                {
                    userWords.Add(uw);
                    return true;
                });

            var llmCallCount = 0;
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
                .ReturnsAsync(() =>
                {
                    llmCallCount++;
                    return new ExplanationResult
                    {
                        IsSuccess = true,
                        Markdown = "**apple**\nA fruit.",
                        ModelName = "fake:model"
                    };
                });

            var service = CreateService();

            // Act 1: Lookup with mixed case and surrounding punctuation.
            var lookupResult = await service.LookupWordAsync(1, "  \"Apple!\"  ", "en", "zh");

            // Assert 1: explanation stored, no UserWord created, no entitlement call, inMyList=false.
            lookupResult.InMyList.Should().BeFalse();
            lookupResult.Explanation.WordText.Should().Be("apple");
            lookupResult.Explanation.MarkdownExplanation.Should().Be("**apple**\nA fruit.");
            collections.Should().ContainSingle(wc => wc.WordText == "apple");
            explanations.Should().ContainSingle(we => we.WordText == "apple");
            userWords.Should().BeEmpty();
            llmCallCount.Should().Be(1);
            _entitlementServiceMock.Verify(e => e.IsPremiumAsync(It.IsAny<int>()), Times.Never);
            _entitlementServiceMock.VerifyGet(e => e.FreeWordCap, Times.Never);

            // Act 2: Follow-up Add reuses cached explanation and creates the UserWord.
            var added = await service.AddUserWordAsync(1, "apple", "en", "zh");

            // Assert 2: same explanation ID, UserWord created, still only 1 LLM call.
            added.Id.Should().Be(lookupResult.Explanation.Id);
            userWords.Should().ContainSingle(uw => uw.UserId == 1 && uw.WordExplanationId == added.Id);
            llmCallCount.Should().Be(1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LookupWordAsync_CacheHit_SkipsLlm_AndReportsInMyList(bool ownedByUser)
        {
            // Arrange
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple** cached",
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(ownedByUser
                    ? new UserWord { UserId = 1, WordCollectionId = 5, WordExplanationId = 100 }
                    : null);

            var service = CreateService();

            // Act
            var result = await service.LookupWordAsync(1, "Apple,", "en", "zh");

            // Assert
            result.Explanation.Id.Should().Be(100);
            result.InMyList.Should().Be(ownedByUser);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
            _userWordRepoMock.Verify(r => r.UpdateAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Theory]
        [InlineData(true, 100)]
        [InlineData(false, 101)]
        public async Task LookupWordAsync_SeveralExplanations_PrefersOwnThenNewest(bool ownsOldest, long expectedId)
        {
            SetupLanguageNames();
            var explanations = new List<WordExplanation>
            {
                new() { Id = 100, WordCollectionId = 5, WordText = "apple", LearningLanguage = "en", ExplanationLanguage = "zh", MarkdownExplanation = "old" },
                new() { Id = 101, WordCollectionId = 5, WordText = "apple", LearningLanguage = "en", ExplanationLanguage = "zh", MarkdownExplanation = "new" },
                new() { Id = 102, WordCollectionId = 5, WordText = "apple", LearningLanguage = "en", ExplanationLanguage = "es", MarkdownExplanation = "other language" },
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(new WordCollection { Id = 5, WordText = "apple" });
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> expr, string? orderBy) =>
                    (orderBy == "Id DESC" ? explanations.OrderByDescending(e => e.Id) : explanations.OrderBy(e => e.Id))
                    .FirstOrDefault(expr.Compile()));
            if (ownsOldest)
            {
                _userWordRepoMock.Setup(r => r.GetListAsync(
                        It.IsAny<Expression<Func<UserWord, bool>>>(), null, true))
                    .ReturnsAsync([new UserWord { UserId = 1, WordCollectionId = 5, WordExplanationId = 100 }]);
            }

            var result = await CreateService().LookupWordAsync(1, "apple", "en", "zh");

            result.Explanation.Id.Should().Be(expectedId);
        }

        [Fact]
        public async Task LookupWordAsync_MissCanonicalizesToExistingOwnedExplanation_ReturnsInMyListTrue()
        {
            // Arrange: user taps typo "applw" (local miss). AI canonicalizes to "apple", which
            // already exists in WordCollection/WordExplanations AND is owned by this user.
            SetupLanguageNames();
            var canonicalCollection = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var canonicalExplanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple**\nA fruit.",
            };
            var ownedUserWord = new UserWord { UserId = 1, WordCollectionId = 5, WordExplanationId = 100 };

            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordCollection, bool>> expr, string? _) =>
                    expr.Compile()(canonicalCollection) ? canonicalCollection : null);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<WordExplanation, bool>> expr, string? _) =>
                    expr.Compile()(canonicalExplanation) ? canonicalExplanation : null);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((Expression<Func<UserWord, bool>> expr, string? _) =>
                    expr.Compile()(ownedUserWord) ? ownedUserWord : null);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("applw", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult
                {
                    IsSuccess = true,
                    Markdown = "**apple**\nCorrected.",
                    ModelName = "fake:model"
                });

            var service = CreateService();

            // Act
            var result = await service.LookupWordAsync(1, "applw", "en", "zh");

            // Assert: inMyList must still be queried against final explanation.Id and return true.
            result.Explanation.Id.Should().Be(100);
            result.InMyList.Should().BeTrue();
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Fact]
        public async Task LookupWordAsync_61stLookupWithinHour_ThrowsRateLimitError_WithoutLlmCall()
        {
            // Arrange: use the real limiter with default 60/hour config.
            SetupLanguageNames();
            var localWord = new WordCollection { Id = 5, WordText = "apple", DeletedAt = null };
            var explanation = new WordExplanation
            {
                Id = 100, WordCollectionId = 5, WordText = "apple",
                LearningLanguage = "en", ExplanationLanguage = "zh",
                MarkdownExplanation = "**apple** cached",
            };
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(localWord);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync(explanation);
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);

            var config = new ConfigurationBuilder().Build();
            var realLimiter = new WordLookupRateLimiter(config, TimeProvider.System);
            var service = CreateService(realLimiter);

            // Act: first 60 lookups succeed; 61st is rate-limited.
            for (var i = 0; i < 60; i++)
            {
                await service.LookupWordAsync(1, "apple", "en", "zh");
            }

            var act = () => service.LookupWordAsync(1, "apple", "en", "zh");

            // Assert
            var ex = await act.Should().ThrowAsync<BusinessException>();
            ex.Which.ErrorCode.Should().Be(VocabularyConstants.LookupRateLimitExceededErrorCode);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task LookupWordAsync_FreeUserAtCap_Succeeds_AndDoesNotTouchEntitlementOrUserWords()
        {
            // Arrange: free user already at cap looks up an uncached word.
            SetupLanguageNames();
            _entitlementServiceMock.Setup(e => e.FreeWordCap).Returns(1);
            _entitlementServiceMock.Setup(e => e.IsPremiumAsync(1)).ReturnsAsync(false);
            _userWordRepoMock.Setup(r => r.GetUserWordsCountAsync(1, null)).ReturnsAsync(500);
            _wordCollectionRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordCollection, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordCollection?)null);
            _wordCollectionRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordCollection>()))
                .ReturnsAsync(5L);
            _wordExplanationRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<WordExplanation, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((WordExplanation?)null);
            _wordExplanationRepoMock.Setup(r => r.InsertReturnIdentityAsync(It.IsAny<WordExplanation>()))
                .ReturnsAsync(100L);
            _languageServiceMock.Setup(l => l.GetMarkdownExplanationWithFallbackAsync("apple", "Chinese", "English"))
                .ReturnsAsync(new ExplanationResult { IsSuccess = true, Markdown = "**apple**\nA fruit.", ModelName = "fake:model" });
            _userWordRepoMock.Setup(r => r.GetFirstOrDefaultAsync(
                    It.IsAny<Expression<Func<UserWord, bool>>>(), It.IsAny<string?>()))
                .ReturnsAsync((UserWord?)null);

            var service = CreateService();

            // Act
            var result = await service.LookupWordAsync(1, "apple", "en", "zh");

            // Assert
            result.Explanation.Id.Should().Be(100L);
            result.InMyList.Should().BeFalse();
            _entitlementServiceMock.Verify(e => e.IsPremiumAsync(It.IsAny<int>()), Times.Never);
            _entitlementServiceMock.VerifyGet(e => e.FreeWordCap, Times.Never);
            _userWordRepoMock.Verify(r => r.InsertAsync(It.IsAny<UserWord>()), Times.Never);
            _userWordRepoMock.Verify(r => r.UpdateAsync(It.IsAny<UserWord>()), Times.Never);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("...")]
        [InlineData("\"!?!\"")]
        public async Task LookupWordAsync_EmptyOrPunctuationOnly_ThrowsWithoutConsumingQuotaOrLlm(string input)
        {
            var service = CreateService();

            var act = () => service.LookupWordAsync(1, input, "en", "zh");

            await act.Should().ThrowAsync<BusinessException>();
            _lookupRateLimiterMock.Verify(r => r.TryAcquire(It.IsAny<int>()), Times.Never);
            _languageServiceMock.Verify(l => l.GetMarkdownExplanationWithFallbackAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("  \"Apple!\"  ", "apple")]
        [InlineData("(well-known),", "well-known")]
        [InlineData("don't!", "don't")]
        [InlineData("“你好。”", "你好")]
        [InlineData("etc.", "etc")]
        [InlineData("...", "")]
        [InlineData("   ", "")]
        [InlineData("", "")]
        public void NormalizeWord_StripsCaseAndSurroundingPunctuation_PreservesInternal(string input, string expected)
        {
            VocabularyService.NormalizeWord(input).Should().Be(expected);
        }

        [Fact]
        public void GetDayWindow_UsesNextCalendarDayOnAucklandSpringForward()
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");

            var window = VocabularyService._GetDayWindow(new DateOnly(2025, 9, 28), timeZone);

            (window.NextStart - window.Start).Should().Be(23 * 60 * 60);
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(window.Start), timeZone)
                .Date.Should().Be(new DateTime(2025, 9, 28));
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(window.NextStart), timeZone)
                .Date.Should().Be(new DateTime(2025, 9, 29));
        }

        [Fact]
        public void GetDayWindow_UsesNextCalendarDayOnAucklandFallBack()
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");

            var window = VocabularyService._GetDayWindow(new DateOnly(2026, 4, 5), timeZone);

            (window.NextStart - window.Start).Should().Be(25 * 60 * 60);
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(window.Start), timeZone)
                .Date.Should().Be(new DateTime(2026, 4, 5));
            TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(window.NextStart), timeZone)
                .Date.Should().Be(new DateTime(2026, 4, 6));
        }

        [Fact]
        public void GetTimestamps_UsesLocalCalendarDateForStartFilter()
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
            var earliest = new DateTimeOffset(2026, 12, 17, 20, 0, 0, TimeSpan.FromHours(13))
                .ToUnixTimeSeconds();
            var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(13));
            var expectedStart = VocabularyService._GetDayWindow(new DateOnly(2026, 12, 17), timeZone).Start;

            var windows = VocabularyService._GetTimestamps(earliest, timeZone, now);

            windows.Should().Contain(window => window.Start == expectedStart);
        }

        [Theory]
        [InlineData(2025, 9, 28, 23)]
        [InlineData(2026, 4, 5, 25)]
        public void GetTimestamps_UsesSameDstWindowAsMemoriesOn_WithHalfOpenBoundaries(
            int year,
            int month,
            int day,
            int expectedHours)
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland");
            var dstDate = new DateOnly(year, month, day);
            var expected = VocabularyService._GetDayWindow(dstDate, timeZone);
            var nextDayNoon = dstDate.AddDays(1).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
            var now = new DateTimeOffset(nextDayNoon, timeZone.GetUtcOffset(nextDayNoon));

            var windows = VocabularyService._GetTimestamps(expected.Start, timeZone, now);

            var actual = windows.Single(window => window.Start == expected.Start);
            actual.Should().Be(expected);
            (actual.NextStart - actual.Start).Should().Be(expectedHours * 60 * 60);

            Func<long, bool> inWindow = timestamp =>
                timestamp >= actual.Start && timestamp < actual.NextStart;
            inWindow(actual.Start).Should().BeTrue();
            inWindow(actual.NextStart - 1).Should().BeTrue();
            inWindow(actual.Start - 1).Should().BeFalse();
            inWindow(actual.NextStart).Should().BeFalse();
        }

        [Fact]
        public async Task MemoriesAsync_UnknownTimezone_ThrowsClearBusinessException()
        {
            var service = CreateService();

            var act = () => service.MemoriesAsync(1, "Not/A-Timezone");

            var exception = await act.Should().ThrowAsync<BusinessException>();
            exception.Which.Message.Should().Contain("Unknown local timezone");
            _userWordRepoMock.Verify(r => r.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<UserWord, bool>>>(), "CreatedAt"), Times.Never);
        }

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("20240230")]
        [InlineData("2024-02-01")]
        public async Task MemoriesOnAsync_InvalidDate_ThrowsClearBusinessException(string yyyyMMdd)
        {
            var service = CreateService();

            var act = () => service.MemoriesOnAsync(1, "UTC", yyyyMMdd);

            var exception = await act.Should().ThrowAsync<BusinessException>();
            exception.Which.Message.Should().Contain("Invalid date format");
        }
    }
}
