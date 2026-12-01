using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Users;
using SharedKernel.Results;

namespace Application.Users.Login;

internal sealed class LoginUserCommandHandler(
    IUsersSearchableRepository users,
    IUsersWritableRepository writableUsers,
    IRefreshTokensWritableRepository refreshTokens,
    IUnitOfWork unitOfWork,
    IPasswordHasher passwordHasher,
    ITokenProvider tokenProvider,
    TimeProvider timeProvider) : ICommandHandler<LoginUserCommand, AccessTokensResponse>
{
    public async Task<CommandResult<AccessTokensResponse>> Handle(LoginUserCommand command, CancellationToken cancellationToken)
    {
        var email = Email.Create(command.Email);

        User? user = email.IsValid ? await users.GetByEmailAsync(email, cancellationToken) : null;

        // Runs even when the user does not exist, so timing does not reveal registered e-mails.
        PasswordVerificationResult verification = passwordHasher.Verify(command.Password, user?.PasswordHash);

        if (user is null || verification == PasswordVerificationResult.Failed)
        {
            return CommandResult.Fail<AccessTokensResponse>(UserErrors.InvalidCredentials);
        }

        string refreshToken = tokenProvider.GenerateRefreshToken();

        refreshTokens.Add(RefreshToken.Issue(
            user.Id,
            tokenProvider.HashRefreshToken(refreshToken),
            timeProvider.GetUtcNow().UtcDateTime,
            tokenProvider.RefreshTokenLifetime));

        await unitOfWork.SaveChangesAsync(cancellationToken);

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            await UpgradePasswordHashAsync(user.Id, command.Password, cancellationToken);
        }

        return CommandResult.Ok(new AccessTokensResponse(tokenProvider.Create(user), refreshToken));
    }

    /// <summary>
    /// The hash was stored with an older format or cost: upgraded now that the plain password is known. Best effort,
    /// and saved after the session on purpose: when the same user logs in from several devices at once, the first
    /// upgrade wins and the others find the user already changed (optimistic concurrency) — their logins must
    /// succeed all the same.
    /// </summary>
    private async Task UpgradePasswordHashAsync(Guid userId, string password, CancellationToken cancellationToken)
    {
        User? tracked = await writableUsers.GetByIdAsync(userId, cancellationToken);

        if (tracked is null)
        {
            return;
        }

        tracked.ChangePasswordHash(passwordHasher.Hash(password));

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DataConflictException)
        {
            // Upgraded by a concurrent login: nothing left to do.
        }
    }
}
