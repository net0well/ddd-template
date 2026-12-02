using Domain.Users;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using SharedKernel.DependencyInjection;

namespace Infrastructure.Users;

internal sealed class RefreshTokensRepository(ApplicationDbContext context) : IRefreshTokensRepository, IInjectScoped
{
    private const int CleanupBatchSize = 5_000;

    public Task<RefreshToken?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        context.RefreshTokens.SingleOrDefaultAsync(rt => rt.TokenHash == tokenHash, cancellationToken);

    public async Task<IReadOnlyList<RefreshToken>> GetActiveByUserIdAsync(
        Guid userId,
        DateTime utcNow,
        CancellationToken cancellationToken = default) =>
        await context.RefreshTokens
            .Where(rt => rt.UserId == userId && rt.RevokedOnUtc == null && rt.ExpiresOnUtc > utcNow)
            .ToListAsync(cancellationToken);

    public void Add(RefreshToken refreshToken) => context.RefreshTokens.Add(refreshToken);

    public async Task<int> DeleteExpiredAsync(DateTime expiredBeforeUtc, CancellationToken cancellationToken = default)
    {
        int total = 0;
        int deleted;

        // In chunks, to keep each statement short: one DELETE of a large backlog would hold its locks, and grow the
        // WAL, for as long as it runs.
        do
        {
            deleted = await context.RefreshTokens
                .Where(rt => rt.ExpiresOnUtc < expiredBeforeUtc)
                .OrderBy(rt => rt.ExpiresOnUtc)
                .Take(CleanupBatchSize)
                .ExecuteDeleteAsync(cancellationToken);

            total += deleted;
        }
        while (deleted == CleanupBatchSize);

        return total;
    }
}
