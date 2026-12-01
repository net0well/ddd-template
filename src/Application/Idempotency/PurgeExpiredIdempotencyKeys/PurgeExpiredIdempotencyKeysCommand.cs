using Application.Abstractions.Messaging;

namespace Application.Idempotency.PurgeExpiredIdempotencyKeys;

/// <summary>Deletes the idempotency keys past their retention. Run by a recurring job; returns how many were deleted.</summary>
public sealed record PurgeExpiredIdempotencyKeysCommand : ICommand<int>;
