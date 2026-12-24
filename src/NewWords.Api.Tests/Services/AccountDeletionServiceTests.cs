using System.Linq.Expressions;
using Api.Framework;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NewWords.Api.Entities;
using NewWords.Api.Exceptions;
using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Repositories;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using SqlSugar;
using Xunit;

namespace NewWords.Api.Tests.Services;

public class AccountDeletionServiceTests
{
    private const int DeletedUserId = 42;

    private readonly Mock<ISqlSugarClient> _db = new();
    private readonly Mock<ITenant> _tenant = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IRepositoryBase<UserSettings>> _settingsRepository = new();
    private readonly Mock<IRepositoryBase<QueryHistory>> _queryHistoryRepository = new();
    private readonly Mock<IUserWordRepository> _userWordRepository = new();
    private readonly Mock<IRepositoryBase<UserEntitlement>> _entitlementRepository = new();
    private readonly Mock<IRepositoryBase<StorePurchaseBinding>> _purchaseBindingRepository = new();
    private readonly Mock<IRepositoryBase<EmailVerificationToken>> _emailVerificationTokenRepository = new();
    private readonly Mock<IRepositoryBase<PasswordResetToken>> _passwordResetTokenRepository = new();
    private readonly Mock<IRepositoryBase<UserExternalLogin>> _userExternalLoginRepository = new();
    private readonly Mock<IStoryRepository> _storyRepository = new();
    private readonly Mock<IRepositoryBase<StoryWord>> _storyWordRepository = new();
    private readonly Mock<IRepositoryBase<UserFavoriteStory>> _favoriteRepository = new();
    private readonly Mock<IRepositoryBase<UserStoryRead>> _storyReadRepository = new();
    private readonly Mock<IRepositoryBase<UserStoryProgress>> _storyProgressRepository = new();
    private readonly Mock<IPasswordVerificationService> _passwordVerificationService = new();
    private readonly Mock<IAppleSignInClient> _appleSignInClient = new();
    private readonly Mock<IExternalLoginTokenRevocationHook> _revocationHook = new();
    private readonly Mock<ILogger<AccountDeletionService>> _logger = new();

    public AccountDeletionServiceTests()
    {
        _db.Setup(database => database.AsTenant()).Returns(_tenant.Object);
        _tenant.Setup(tenant => tenant.BeginTranAsync()).Returns(Task.CompletedTask);
        _tenant.Setup(tenant => tenant.CommitTranAsync()).Returns(Task.CompletedTask);
        _tenant.Setup(tenant => tenant.RollbackTranAsync()).Returns(Task.CompletedTask);

        SetupDelete(_settingsRepository);
        SetupDelete(_queryHistoryRepository);
        SetupDelete(_entitlementRepository);
        SetupDelete(_purchaseBindingRepository);
        SetupDelete(_emailVerificationTokenRepository);
        SetupDelete(_passwordResetTokenRepository);
        SetupDelete(_userExternalLoginRepository);
        SetupDelete(_storyWordRepository);
        SetupDelete(_favoriteRepository);
        SetupDelete(_storyReadRepository);
        SetupDelete(_storyProgressRepository);
        _userWordRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<UserWord, bool>>>()))
            .ReturnsAsync(true);
        _storyRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<Story, bool>>>()))
            .ReturnsAsync(true);
        _userRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<User>()))
            .ReturnsAsync(true);
        _storyRepository
            .Setup(repository => repository.DecrementFavoriteCountsForUserAsync(DeletedUserId))
            .Returns(Task.CompletedTask);
        _revocationHook
            .Setup(hook => hook.RevokeAsync(It.IsAny<User>()))
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task DeleteAccount_PasswordUser_WithCorrectPassword_RemovesOwnedDataAndPreservesSharedRows()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "alice@example.com",
            PasswordHash = "bcrypt-hash",
        };
        var ownedStories = new List<Story>
        {
            new() { Id = 100, UserId = DeletedUserId },
            new() { Id = 101, UserId = DeletedUserId },
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _passwordVerificationService
            .Setup(service => service.VerifyAsync(user, "correct-password"))
            .ReturnsAsync(true);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync(ownedStories);

        var favoriteFilters = new List<Expression<Func<UserFavoriteStory, bool>>>();
        _favoriteRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<UserFavoriteStory, bool>>>()))
            .Callback<Expression<Func<UserFavoriteStory, bool>>>(filter => favoriteFilters.Add(filter))
            .ReturnsAsync(true);
        var readFilters = new List<Expression<Func<UserStoryRead, bool>>>();
        _storyReadRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<UserStoryRead, bool>>>()))
            .Callback<Expression<Func<UserStoryRead, bool>>>(filter => readFilters.Add(filter))
            .ReturnsAsync(true);
        var progressFilters = new List<Expression<Func<UserStoryProgress, bool>>>();
        _storyProgressRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<UserStoryProgress, bool>>>()))
            .Callback<Expression<Func<UserStoryProgress, bool>>>(filter => progressFilters.Add(filter))
            .ReturnsAsync(true);
        Expression<Func<StoryWord, bool>>? storyWordFilter = null;
        _storyWordRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<StoryWord, bool>>>()))
            .Callback<Expression<Func<StoryWord, bool>>>(filter => storyWordFilter = filter)
            .ReturnsAsync(true);
        Expression<Func<Story, bool>>? storyFilter = null;
        _storyRepository
            .Setup(repository => repository.DeleteAsync(It.IsAny<Expression<Func<Story, bool>>>()))
            .Callback<Expression<Func<Story, bool>>>(filter => storyFilter = filter)
            .ReturnsAsync(true);

        var service = CreateService();

        var deleted = await service.DeleteAccountAsync(
            DeletedUserId,
            new DeleteAccountRequest { Password = "correct-password" });

        deleted.Should().BeTrue();
        _revocationHook.Verify(hook => hook.RevokeAsync(user), Times.Once);
        _storyRepository.Verify(
            repository => repository.DecrementFavoriteCountsForUserAsync(DeletedUserId), Times.Once);
        _userWordRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserWord, bool>>>()), Times.Once);
        _settingsRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserSettings, bool>>>()), Times.Once);
        _queryHistoryRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<QueryHistory, bool>>>()), Times.Once);
        _entitlementRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserEntitlement, bool>>>()), Times.Once);
        _purchaseBindingRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<StorePurchaseBinding, bool>>>()), Times.Once);
        _emailVerificationTokenRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<EmailVerificationToken, bool>>>()), Times.Once);
        _passwordResetTokenRepository.Verify(repository => repository.DeleteAsync(
            It.Is<Expression<Func<PasswordResetToken, bool>>>(predicate =>
                predicate.Compile()(new PasswordResetToken { UserId = DeletedUserId }) &&
                !predicate.Compile()(new PasswordResetToken { UserId = DeletedUserId + 1 }))), Times.Once);
        _userExternalLoginRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserExternalLogin, bool>>>()), Times.Once);
        _userRepository.Verify(repository => repository.DeleteAsync(user), Times.Once);

        favoriteFilters.Should().HaveCount(2);
        favoriteFilters[0].Compile()(
            new UserFavoriteStory { UserId = DeletedUserId, StoryId = 200 }).Should().BeTrue();
        favoriteFilters[0].Compile()(new UserFavoriteStory { UserId = 7, StoryId = 200 }).Should().BeFalse();
        favoriteFilters[1].Compile()(new UserFavoriteStory { UserId = 7, StoryId = 100 }).Should().BeTrue();
        favoriteFilters[1].Compile()(new UserFavoriteStory { UserId = 7, StoryId = 200 }).Should().BeFalse();

        readFilters.Should().HaveCount(2);
        readFilters[0].Compile()(new UserStoryRead { UserId = DeletedUserId, StoryId = 200 }).Should().BeTrue();
        readFilters[1].Compile()(new UserStoryRead { UserId = 7, StoryId = 101 }).Should().BeTrue();
        var progressFilter = progressFilters.Should().ContainSingle().Which.Compile();
        progressFilter(new UserStoryProgress { UserId = DeletedUserId, LearningLanguage = "de" }).Should().BeTrue();
        progressFilter(new UserStoryProgress { UserId = 7, LearningLanguage = "de" }).Should().BeFalse();
        storyWordFilter.Should().NotBeNull();
        storyWordFilter!.Compile()(new StoryWord { StoryId = 100 }).Should().BeTrue();
        storyWordFilter.Compile()(new StoryWord { StoryId = 200 }).Should().BeFalse();
        storyFilter.Should().NotBeNull();
        storyFilter!.Compile()(new Story { Id = 101 }).Should().BeTrue();
        storyFilter.Compile()(new Story { Id = 200 }).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteAccount_PasswordUser_WithoutPassword_LeavesDataUntouched()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "alice@example.com",
            PasswordHash = "bcrypt-hash",
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);

        var act = () => CreateService().DeleteAccountAsync(DeletedUserId);

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("Password is required to delete this account.");
        _passwordVerificationService.Verify(
            service => service.VerifyAsync(It.IsAny<User>(), It.IsAny<string>()), Times.Never);
        _revocationHook.Verify(hook => hook.RevokeAsync(It.IsAny<User>()), Times.Never);
        _userRepository.Verify(repository => repository.DeleteAsync(It.IsAny<User>()), Times.Never);
        _tenant.Verify(tenant => tenant.BeginTranAsync(), Times.Never);
    }

    [Fact]
    public async Task DeleteAccount_PasswordUser_WithWrongPassword_LeavesDataUntouched()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "alice@example.com",
            PasswordHash = "bcrypt-hash",
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _passwordVerificationService
            .Setup(service => service.VerifyAsync(user, "wrong-password"))
            .ReturnsAsync(false);

        var act = () => CreateService().DeleteAccountAsync(
            DeletedUserId,
            new DeleteAccountRequest { Password = "wrong-password" });

        await act.Should().ThrowAsync<BusinessException>()
            .WithMessage("Password is incorrect.");
        _passwordVerificationService.Verify(
            service => service.VerifyAsync(user, "wrong-password"), Times.Once);
        _revocationHook.Verify(hook => hook.RevokeAsync(It.IsAny<User>()), Times.Never);
        _userRepository.Verify(repository => repository.DeleteAsync(It.IsAny<User>()), Times.Never);
        _tenant.Verify(tenant => tenant.BeginTranAsync(), Times.Never);
    }

    [Fact]
    public async Task DeleteAccount_HookFailureLeavesLocalDeletionUntouched()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "alice@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _revocationHook
            .Setup(hook => hook.RevokeAsync(user))
            .ThrowsAsync(new InvalidOperationException("provider unavailable"));

        var service = CreateService();

        var act = () => service.DeleteAccountAsync(DeletedUserId);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("provider unavailable");
        _tenant.Verify(tenant => tenant.BeginTranAsync(), Times.Never);
        _userRepository.Verify(repository => repository.DeleteAsync(It.IsAny<User>()), Times.Never);
        _userWordRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserWord, bool>>>()), Times.Never);
        _favoriteRepository.Verify(repository => repository.DeleteAsync(
            It.IsAny<Expression<Func<UserFavoriteStory, bool>>>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAccount_WhenUserDeleteReturnsFalse_ThrowsAndDoesNotCommit()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "alice@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _userRepository
            .Setup(repository => repository.DeleteAsync(user))
            .ReturnsAsync(false);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync([]);

        var service = CreateService();

        var act = () => service.DeleteAccountAsync(DeletedUserId);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Account deletion did not remove the user account.");
        _tenant.Verify(tenant => tenant.CommitTranAsync(), Times.Never);
        _tenant.Verify(tenant => tenant.RollbackTranAsync(), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_GoogleOnlyUser_DeletesWithoutReauthenticationBody()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "google@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync([]);
        var deleted = await CreateService().DeleteAccountAsync(DeletedUserId);

        deleted.Should().BeTrue();
        _passwordVerificationService.Verify(
            service => service.VerifyAsync(It.IsAny<User>(), It.IsAny<string>()), Times.Never);
        _userRepository.Verify(repository => repository.DeleteAsync(user), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_AppleOnlyUser_DeletesWithoutReauthenticationBody()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "apple@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync([]);

        var deleted = await CreateService().DeleteAccountAsync(DeletedUserId);

        deleted.Should().BeTrue();
        _passwordVerificationService.Verify(
            service => service.VerifyAsync(It.IsAny<User>(), It.IsAny<string>()), Times.Never);
        _userRepository.Verify(repository => repository.DeleteAsync(user), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_AppleRefreshToken_IsRevokedBeforeDeletion()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "apple@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync([]);
        _userExternalLoginRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync([
                new UserExternalLogin
                {
                    UserId = DeletedUserId,
                    Provider = AppleAuthService.Provider,
                    RefreshToken = "apple-refresh-token",
                },
            ]);
        var events = new List<string>();
        _appleSignInClient
            .Setup(client => client.RevokeRefreshTokenAsync("apple-refresh-token"))
            .Callback(() => events.Add("revoke"))
            .Returns(Task.CompletedTask);
        _userRepository
            .Setup(repository => repository.DeleteAsync(user))
            .Callback(() => events.Add("delete"))
            .ReturnsAsync(true);
        var revocationHook = new AppleExternalLoginTokenRevocationHook(
            _userExternalLoginRepository.Object,
            _appleSignInClient.Object,
            NullLogger<AppleExternalLoginTokenRevocationHook>.Instance);

        var deleted = await CreateService(revocationHook).DeleteAccountAsync(DeletedUserId);

        deleted.Should().BeTrue();
        events.Should().Equal("revoke", "delete");
    }

    [Fact]
    public async Task DeleteAccount_AppleRevocationFailure_StillDeletesLocalAccount()
    {
        var user = new User
        {
            Id = DeletedUserId,
            Email = "apple@example.com",
            PasswordHash = string.Empty,
        };
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync(user);
        _storyRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, true))
            .ReturnsAsync([]);
        _userExternalLoginRepository
            .Setup(repository => repository.GetListAsync(
                It.IsAny<Expression<Func<UserExternalLogin, bool>>>(), null))
            .ReturnsAsync([
                new UserExternalLogin
                {
                    UserId = DeletedUserId,
                    Provider = AppleAuthService.Provider,
                    RefreshToken = "apple-refresh-token",
                },
            ]);
        _appleSignInClient
            .Setup(client => client.RevokeRefreshTokenAsync("apple-refresh-token"))
            .ThrowsAsync(new HttpRequestException("Apple unavailable"));
        var revocationHook = new AppleExternalLoginTokenRevocationHook(
            _userExternalLoginRepository.Object,
            _appleSignInClient.Object,
            NullLogger<AppleExternalLoginTokenRevocationHook>.Instance);

        var deleted = await CreateService(revocationHook).DeleteAccountAsync(DeletedUserId);

        deleted.Should().BeTrue();
        _userRepository.Verify(repository => repository.DeleteAsync(user), Times.Once);
    }

    [Fact]
    public async Task DeleteAccount_ReturnsFalseForMissingOrAlreadyDeletedUser()
    {
        _userRepository
            .Setup(repository => repository.GetFirstOrDefaultAsync(
                It.IsAny<Expression<Func<User, bool>>>(), null))
            .ReturnsAsync((User?)null);

        var deleted = await CreateService().DeleteAccountAsync(DeletedUserId);

        deleted.Should().BeFalse();
        _revocationHook.Verify(hook => hook.RevokeAsync(It.IsAny<User>()), Times.Never);
        _tenant.Verify(tenant => tenant.BeginTranAsync(), Times.Never);
    }

    private AccountDeletionService CreateService(
        IExternalLoginTokenRevocationHook? revocationHook = null)
    {
        return new AccountDeletionService(
            _db.Object,
            _userRepository.Object,
            _settingsRepository.Object,
            _queryHistoryRepository.Object,
            _userWordRepository.Object,
            _entitlementRepository.Object,
            _purchaseBindingRepository.Object,
            _emailVerificationTokenRepository.Object,
            _passwordResetTokenRepository.Object,
            _userExternalLoginRepository.Object,
            _storyRepository.Object,
            _storyWordRepository.Object,
            _favoriteRepository.Object,
            _storyReadRepository.Object,
            _storyProgressRepository.Object,
            _passwordVerificationService.Object,
            revocationHook ?? _revocationHook.Object,
            _logger.Object);
    }

    private static void SetupDelete<TEntity>(Mock<IRepositoryBase<TEntity>> repository)
        where TEntity : class, new()
    {
        repository
            .Setup(item => item.DeleteAsync(It.IsAny<Expression<Func<TEntity, bool>>>()))
            .ReturnsAsync(true);
    }
}
