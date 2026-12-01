using Application.Abstractions.Idempotency;
using Application.Abstractions.Messaging;
using SharedKernel.Results;

namespace Application.Idempotency.PurgeExpiredIdempotencyKeys;

internal sealed class PurgeExpiredIdempotencyKeysCommandHandler(IIdempotencyStore idempotencyStore)
    : ICommandHandler<PurgeExpiredIdempotencyKeysCommand, int>
{
    public async Task<CommandResult<int>> Handle(PurgeExpiredIdempotencyKeysCommand command, CancellationToken cancellationToken) =>
        CommandResult.Ok(await idempotencyStore.DeleteExpiredAsync(cancellationToken));
}
