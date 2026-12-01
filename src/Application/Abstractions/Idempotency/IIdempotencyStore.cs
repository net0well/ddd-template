namespace Application.Abstractions.Idempotency;

/// <summary>
/// Remembers the requests sent with an <c>Idempotency-Key</c>, so a repeat gets the original response instead of
/// running the operation again. Kept in the database, so every instance of the service sees the same keys.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Claims <paramref name="key"/> for a request whose content hashes to <paramref name="requestHash"/>: the request
    /// may run only when the result is <see cref="IdempotencyClaimStatus.Claimed"/>.
    /// </summary>
    Task<IdempotencyClaim> TryClaimAsync(string key, string requestHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the response that repeats of the request will get — only while <paramref name="claimToken"/> still
    /// holds the key.
    /// </summary>
    Task CompleteAsync(string key, Guid claimToken, IdempotentResponse response, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets a key whose request failed, so the client can fix it and send it again with the same key — only while
    /// <paramref name="claimToken"/> still holds the key.
    /// </summary>
    Task ReleaseAsync(string key, Guid claimToken, CancellationToken cancellationToken = default);

    /// <returns>How many keys older than the retention were deleted.</returns>
    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default);
}
