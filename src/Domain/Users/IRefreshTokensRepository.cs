namespace Domain.Users;

/// <summary>
/// Repository of the <see cref="RefreshToken"/> aggregate. Never saves: the unit of work commits what changed, except
/// for <see cref="DeleteExpiredAsync"/>.
/// </summary>
public interface IRefreshTokensRepository
{
    /// <summary>Loads the token. What its methods change is saved by the unit of work.</summary>
    Task<RefreshToken?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>Loads the tokens of the user that are neither revoked nor expired.</summary>
    Task<IReadOnlyList<RefreshToken>> GetActiveByUserIdAsync(
        Guid userId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    void Add(RefreshToken refreshToken);

    /// <summary>
    /// Bulk delete that runs <b>immediately</b> (it does not wait for the unit of work).
    /// </summary>
    /// <returns>How many tokens were deleted.</returns>
    Task<int> DeleteExpiredAsync(DateTime expiredBeforeUtc, CancellationToken cancellationToken = default);
}
