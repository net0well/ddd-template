using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Users;
using Application.Users.Login;
using Application.UnitTests.Abstractions;
using Domain.Users;
using SharedKernel.Results;

namespace Application.UnitTests.Users;

public sealed class LoginUserCommandHandlerTests : BaseHandlerTest
{
    private const string Password = "Password123";

    private readonly IUsersRepository _users = Substitute.For<IUsersRepository>();
    private readonly IRefreshTokensRepository _refreshTokens = Substitute.For<IRefreshTokensRepository>();
    private readonly IPasswordHasher _passwordHasher = Substitute.For<IPasswordHasher>();
    private readonly ITokenProvider _tokenProvider = Substitute.For<ITokenProvider>();
    private readonly LoginUserCommandHandler _handler;

    public LoginUserCommandHandlerTests()
    {
        _tokenProvider.Create(Arg.Any<User>()).Returns("access-token");
        _tokenProvider.GenerateRefreshToken().Returns("refresh-token");
        _tokenProvider.HashRefreshToken("refresh-token").Returns("refresh-token-hash");
        _tokenProvider.RefreshTokenLifetime.Returns(TimeSpan.FromDays(7));

        _handler = new LoginUserCommandHandler(
            _users, _refreshTokens, UnitOfWork, _passwordHasher, _tokenProvider, Clock);
    }

    [Fact]
    public async Task Handle_Should_ReturnInvalidCredentials_AndStillVerify_WhenUserDoesNotExist()
    {
        // Act
        CommandResult<AccessTokensResponse> result = await _handler.Handle(
            new LoginUserCommand("missing@example.com", Password),
            CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(UserErrors.InvalidCredentials);
        _passwordHasher.Received(1).Verify(Password, null);
    }

    [Fact]
    public async Task Handle_Should_ReturnInvalidCredentials_WhenPasswordIsWrong()
    {
        // Arrange
        ExistingUser();
        _passwordHasher.Verify(Arg.Any<string>(), Arg.Any<string?>()).Returns(PasswordVerificationResult.Failed);

        // Act
        CommandResult<AccessTokensResponse> result = await _handler.Handle(
            new LoginUserCommand("john@example.com", "wrong"),
            CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(UserErrors.InvalidCredentials);
        _refreshTokens.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task Handle_Should_StoreOnlyTheRefreshTokenHash_AndReturnTokens()
    {
        // Arrange
        User user = ExistingUser();
        _passwordHasher.Verify(Password, user.PasswordHash).Returns(PasswordVerificationResult.Success);

        // Act
        CommandResult<AccessTokensResponse> result = await _handler.Handle(
            new LoginUserCommand("John@Example.com", Password),
            CancellationToken.None);

        // Assert
        result.Data.ShouldBe(new AccessTokensResponse("access-token", "refresh-token"));
        _refreshTokens.Received(1).Add(Arg.Is<RefreshToken>(t =>
            t.UserId == user.Id && t.TokenHash == "refresh-token-hash" && t.ExpiresOnUtc == UtcNow.AddDays(7)));
        user.PasswordHash.ShouldBe("stored-hash");
        await UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_Should_UpgradeTheStoredHash_WhenRehashIsNeeded()
    {
        // Arrange
        User user = ExistingUser();
        _passwordHasher.Verify(Password, user.PasswordHash).Returns(PasswordVerificationResult.SuccessRehashNeeded);
        _passwordHasher.Hash(Password).Returns("new-hash");
        string? hashWhenTheSessionWasSaved = null;
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(
            _ =>
            {
                hashWhenTheSessionWasSaved = user.PasswordHash;
                return Task.FromResult(1);
            },
            _ => Task.FromResult(1));

        // Act
        CommandResult<AccessTokensResponse> result = await _handler.Handle(
            new LoginUserCommand("john@example.com", Password),
            CancellationToken.None);

        // Assert: the session first, then the upgrade of the same (tracked) user on its own
        result.Success.ShouldBeTrue();
        hashWhenTheSessionWasSaved.ShouldBe("stored-hash");
        user.PasswordHash.ShouldBe("new-hash");
        await UnitOfWork.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_Should_StillLogIn_WhenAConcurrentLoginUpgradedTheHashFirst()
    {
        // Arrange
        User user = ExistingUser();
        _passwordHasher.Verify(Password, user.PasswordHash).Returns(PasswordVerificationResult.SuccessRehashNeeded);
        _passwordHasher.Hash(Password).Returns("new-hash");
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult(1),
            _ => throw new DataConflictException("Changed by another request.", new InvalidOperationException()));

        // Act
        CommandResult<AccessTokensResponse> result = await _handler.Handle(
            new LoginUserCommand("john@example.com", Password),
            CancellationToken.None);

        // Assert
        result.Data.ShouldBe(new AccessTokensResponse("access-token", "refresh-token"));
    }

    private User ExistingUser()
    {
        var user = User.Create(Email.Create("john@example.com"), "John", "Doe", "stored-hash");

        _users.GetByEmailAsync(user.Email, Arg.Any<CancellationToken>()).Returns(user);

        return user;
    }
}
