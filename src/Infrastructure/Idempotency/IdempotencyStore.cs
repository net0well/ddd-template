using Application.Abstractions.Idempotency;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SharedKernel.DependencyInjection;

namespace Infrastructure.Idempotency;

/// <summary>
/// Idempotency keys in PostgreSQL. The claim is a single <c>INSERT ... ON CONFLICT DO NOTHING</c>, so of two requests
/// sent with the same key, on any instances, exactly one gets to run.
/// </summary>
/// <remarks>
/// Each claim carries a random token, required to complete or release the key: a request that ran past
/// <see cref="IdempotencyOptions.InProgressTimeoutInSeconds"/> and lost its key to a repeat can neither overwrite
/// the response of the new holder nor delete its claim.
/// </remarks>
internal sealed class IdempotencyStore(
    ApplicationDbContext context,
    TimeProvider timeProvider,
    IOptions<IdempotencyOptions> options) : IIdempotencyStore, IInjectScoped
{
    private const int CleanupBatchSize = 5_000;

    // A constant, so the values ({0}…{3}) always travel as parameters.
    private const string ClaimSql =
        "INSERT INTO " + Schemas.Default + "." + IdempotencyKeyConfiguration.TableName +
        " (\"key\", request_hash, claim_token, created_on_utc) VALUES ({0}, {1}, {2}, {3}) ON CONFLICT (\"key\") DO NOTHING";

    private static readonly IdempotencyClaim InProgress = new(IdempotencyClaimStatus.InProgress);
    private static readonly IdempotencyClaim KeyReused = new(IdempotencyClaimStatus.KeyReused);

    private readonly IdempotencyOptions _options = options.Value;

    public async Task<IdempotencyClaim> TryClaimAsync(string key, string requestHash, CancellationToken cancellationToken = default)
    {
        // Twice at most: the request holding the key may fail and release it between the insert and the read.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var token = Guid.NewGuid();

            if (await context.Database.ExecuteSqlRawAsync(ClaimSql, [key, requestHash, token, utcNow], cancellationToken) == 1)
            {
                return new IdempotencyClaim(IdempotencyClaimStatus.Claimed, token);
            }

            // The request that holds the key never completed (its process died): after the timeout, a repeat of the
            // same request takes the key over with a new token. Conditional and atomic, so only one repeat can.
            DateTime staleBefore = utcNow.AddSeconds(-_options.InProgressTimeoutInSeconds);

            int takenOver = await context.IdempotencyKeys
                .Where(entry => entry.Key == key &&
                                entry.RequestHash == requestHash &&
                                entry.StatusCode == null &&
                                entry.CreatedOnUtc < staleBefore)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(entry => entry.ClaimToken, token)
                        .SetProperty(entry => entry.CreatedOnUtc, utcNow),
                    cancellationToken);

            if (takenOver == 1)
            {
                return new IdempotencyClaim(IdempotencyClaimStatus.Claimed, token);
            }

            IdempotencyKey? existing = await context.IdempotencyKeys
                .AsNoTracking()
                .SingleOrDefaultAsync(entry => entry.Key == key, cancellationToken);

            if (existing is not null)
            {
                return Describe(existing, requestHash);
            }
        }

        // Claimed and released twice in a row by other requests with the same key, all within this call: other copies
        // of the request are running right now, so this one must not run unprotected; the client retries it.
        return InProgress;
    }

    public async Task CompleteAsync(string key, Guid claimToken, IdempotentResponse response, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);

        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await context.IdempotencyKeys
            .Where(entry => entry.Key == key && entry.ClaimToken == claimToken && entry.StatusCode == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(entry => entry.StatusCode, response.StatusCode)
                    .SetProperty(entry => entry.ResponseBody, response.Body)
                    .SetProperty(entry => entry.Location, response.Location)
                    .SetProperty(entry => entry.CompletedOnUtc, utcNow),
                cancellationToken);
    }

    public async Task ReleaseAsync(string key, Guid claimToken, CancellationToken cancellationToken = default) =>
        await context.IdempotencyKeys
            .Where(entry => entry.Key == key && entry.ClaimToken == claimToken && entry.StatusCode == null)
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        DateTime cutoff = timeProvider.GetUtcNow().UtcDateTime.AddHours(-_options.RetentionInHours);
        int total = 0;
        int deleted;

        // In chunks, to keep each statement short.
        do
        {
            deleted = await context.IdempotencyKeys
                .Where(entry => entry.CreatedOnUtc < cutoff)
                .OrderBy(entry => entry.CreatedOnUtc)
                .Take(CleanupBatchSize)
                .ExecuteDeleteAsync(cancellationToken);

            total += deleted;
        }
        while (deleted == CleanupBatchSize);

        return total;
    }

    private static IdempotencyClaim Describe(IdempotencyKey existing, string requestHash)
    {
        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return KeyReused;
        }

        return existing.StatusCode is int statusCode
            ? new IdempotencyClaim(
                IdempotencyClaimStatus.Completed,
                Response: new IdempotentResponse(statusCode, existing.ResponseBody ?? string.Empty, existing.Location))
            : InProgress;
    }
}
