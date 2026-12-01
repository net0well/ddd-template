namespace Application.Abstractions.Idempotency;

/// <param name="Status">What the request may do with the key.</param>
/// <param name="Token">
/// Proof of ownership, when <paramref name="Status"/> is <see cref="IdempotencyClaimStatus.Claimed"/>: completing or
/// releasing the key requires it, so a request that ran past the timeout and lost its key to a repeat can no longer
/// touch it.
/// </param>
/// <param name="Response">The response to replay, when <paramref name="Status"/> is <see cref="IdempotencyClaimStatus.Completed"/>.</param>
public sealed record IdempotencyClaim(
    IdempotencyClaimStatus Status,
    Guid Token = default,
    IdempotentResponse? Response = null);
