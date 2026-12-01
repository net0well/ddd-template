using Application.Abstractions.Messaging;
using Application.Idempotency.PurgeExpiredIdempotencyKeys;
using Hangfire;
using Jobs.Abstractions;
using Microsoft.Extensions.Logging;
using SharedKernel.Results;

namespace Jobs.Recurring;

/// <summary>Deletes the idempotency keys past their retention, every hour.</summary>
[AutomaticRetry(Attempts = 3, ExceptOn = new[] { typeof(PermanentJobFailureException) })]
internal sealed partial class PurgeExpiredIdempotencyKeysJob(
    ICommandHandler<PurgeExpiredIdempotencyKeysCommand, int> handler,
    ILogger<PurgeExpiredIdempotencyKeysJob> logger) : JobBase(logger)
{
    private readonly ILogger<PurgeExpiredIdempotencyKeysJob> _logger = logger;

    public override string Id => "purge-expired-idempotency-keys";

    public override string Cron => Hangfire.Cron.Hourly();

    public override string Queue => Queues.Maintenance;

    protected override async Task RunAsync(CancellationToken cancellationToken)
    {
        CommandResult<int> result = await handler.Handle(new PurgeExpiredIdempotencyKeysCommand(), cancellationToken);

        EnsureSuccess(result);

        LogDeleted(_logger, result.Data);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired idempotency key(s)")]
    private static partial void LogDeleted(ILogger logger, int count);
}
