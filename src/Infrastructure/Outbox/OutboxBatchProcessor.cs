using System.Diagnostics;
using System.Text.Json;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedKernel.DependencyInjection;
using SharedKernel.Events;

namespace Infrastructure.Outbox;

/// <summary>
/// Claims one batch of pending messages (<c>FOR UPDATE SKIP LOCKED</c>, so instances never take the same rows),
/// delivers each one to its handlers and records the outcome in a single save.
/// </summary>
/// <remarks>
/// The rows stay locked while the handlers run and are released by the commit, or by the database if the
/// process dies. Each handler runs in its own DI scope (its own DbContext), so a handler that fails halfway can
/// never leak its changes into another handler's save, and it is cancelled after
/// <see cref="OutboxOptions.HandlerTimeoutInSeconds"/>, so a stuck handler cannot hold the rows forever. Anything a
/// handler throws, timeouts included, is a failed attempt of that message only: it never aborts the batch.
/// </remarks>
internal sealed partial class OutboxBatchProcessor(
    ApplicationDbContext context,
    DomainEventSerializer serializer,
    IServiceScopeFactory serviceScopeFactory,
    TimeProvider timeProvider,
    IOptions<OutboxOptions> options,
    ILogger<OutboxBatchProcessor> logger) : IInjectScoped
{
    private const int CleanupBatchSize = 5_000;

    // Same predicate as the partial index ix_outbox_messages_pending, ordered by its key. A constant, so the
    // values ({0}, {1}) always travel as parameters.
    private const string PendingMessagesSql =
        "SELECT * FROM " + Schemas.Default + "." + OutboxMessageConfiguration.TableName + """

         WHERE processed_on_utc IS NULL
           AND dead_lettered_on_utc IS NULL
           AND (next_attempt_on_utc IS NULL OR next_attempt_on_utc <= {0})
         ORDER BY occurred_on_utc
         LIMIT {1}
         FOR UPDATE SKIP LOCKED
        """;

    private static readonly ActivitySource ActivitySource = new(OutboxDiagnostics.ActivitySourceName);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private readonly OutboxOptions _options = options.Value;

    /// <returns>How many messages were claimed.</returns>
    public async Task<int> ProcessAsync(CancellationToken cancellationToken)
    {
        IExecutionStrategy strategy = context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(ProcessBatchAsync, cancellationToken);
    }

    /// <summary>Deletes processed messages older than the retention, in chunks to keep each statement short.</summary>
    /// <returns>How many messages were deleted.</returns>
    public async Task<int> DeleteProcessedAsync(CancellationToken cancellationToken)
    {
        DateTime cutoff = timeProvider.GetUtcNow().UtcDateTime.AddDays(-_options.RetentionInDays);
        int total = 0;
        int deleted;

        do
        {
            deleted = await context.OutboxMessages
                .Where(message => message.ProcessedOnUtc < cutoff)
                .OrderBy(message => message.ProcessedOnUtc)
                .Take(CleanupBatchSize)
                .ExecuteDeleteAsync(cancellationToken);

            total += deleted;
        }
        while (deleted == CleanupBatchSize);

        return total;
    }

    // Only the host shutting down cancels a delivery. Any other OperationCanceledException (an HttpClient timeout,
    // the handler timeout) is a failure of the handler that threw it.
    private static bool IsShutdown(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    // 2 s, 4 s, 8 s... capped at five minutes.
    private static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Pow(2, attempts)));

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        // READ COMMITTED (the default): stricter isolation makes SKIP LOCKED fail with serialization errors.
        await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        DateTime utcNow = timeProvider.GetUtcNow().UtcDateTime;

        List<OutboxMessage> messages = await context.OutboxMessages
            .FromSqlRaw(PendingMessagesSql, utcNow, _options.BatchSize)
            .TagWith(OutboxDiagnostics.PollingQueryTag)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return 0;
        }

        Guid[] ids = [.. messages.Select(message => message.Id)];

        HashSet<(Guid, string)> consumed = [.. (await context.OutboxMessageConsumers
            .AsNoTracking()
            .Where(consumer => ids.Contains(consumer.OutboxMessageId))
            .ToListAsync(cancellationToken))
            .Select(consumer => (consumer.OutboxMessageId, consumer.Handler))];

        // The handlers of an event type are resolved once per batch, not once per message.
        var handlersByEventType = new Dictionary<Type, string[]>();

        foreach (OutboxMessage message in messages)
        {
            await DeliverAsync(message, consumed, handlersByEventType, utcNow, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return messages.Count;
    }

    private async Task DeliverAsync(
        OutboxMessage message,
        HashSet<(Guid, string)> consumed,
        Dictionary<Type, string[]> handlersByEventType,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        IDomainEvent? domainEvent;

        try
        {
            domainEvent = serializer.Deserialize(message.Type, message.Content);
        }
        catch (JsonException exception)
        {
            DeadLetter(message, utcNow, $"Invalid content: {exception.Message}");
            return;
        }

        if (domainEvent is null)
        {
            DeadLetter(message, utcNow, $"Unknown event type '{message.Type}'.");
            return;
        }

        // Continues the trace of the request that raised the event: handler logs share its trace_id.
        using Activity? activity = ActivitySource.StartActivity(
            $"outbox {domainEvent.GetType().Name}",
            ActivityKind.Consumer,
            message.TraceParent);
        activity?.SetTag("messaging.system", "outbox");
        activity?.SetTag("messaging.message.id", message.Id);
        activity?.SetTag("outbox.attempt", message.Attempts + 1);

        string? failure;

        try
        {
            failure = await InvokeHandlersAsync(message, domainEvent, consumed, handlersByEventType, activity, cancellationToken);
        }
        catch (Exception exception) when (!IsShutdown(exception, cancellationToken))
        {
            // The handlers could not even be built (a missing or broken dependency). A failed attempt of this
            // message, retried and eventually dead-lettered, instead of a broken batch that stalls the outbox.
            failure = $"Resolving the handlers failed: {exception.Message}";

            activity?.AddException(exception);
            LogHandlerResolutionFailed(logger, exception, message.Id);
        }

        if (failure is null)
        {
            message.ProcessedOnUtc = utcNow;
            message.Error = null;
            return;
        }

        activity?.SetStatus(ActivityStatusCode.Error, failure);

        message.Attempts++;
        message.Error = failure;

        if (message.Attempts >= _options.MaxAttempts)
        {
            DeadLetter(message, utcNow, failure);
            return;
        }

        message.NextAttemptOnUtc = utcNow + Backoff(message.Attempts);
    }

    /// <returns>The last failure, or <see langword="null"/> when every pending handler succeeded.</returns>
    private async Task<string?> InvokeHandlersAsync(
        OutboxMessage message,
        IDomainEvent domainEvent,
        HashSet<(Guid, string)> consumed,
        Dictionary<Type, string[]> handlersByEventType,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        Type eventType = domainEvent.GetType();

        if (!handlersByEventType.TryGetValue(eventType, out string[]? handlerNames))
        {
            handlerNames = await ResolveHandlerNamesAsync(eventType);
            handlersByEventType[eventType] = handlerNames;
        }

        string? failure = null;

        for (int index = 0; index < handlerNames.Length; index++)
        {
            string handlerName = handlerNames[index];

            if (consumed.Contains((message.Id, handlerName)))
            {
                continue;
            }

            try
            {
                await InvokeHandlerAsync(domainEvent, index, cancellationToken);

                context.OutboxMessageConsumers.Add(new OutboxMessageConsumer { OutboxMessageId = message.Id, Handler = handlerName });
            }
            catch (Exception exception) when (!IsShutdown(exception, cancellationToken))
            {
                // The other handlers still run; only the failed ones run again on the retry.
                failure = $"{handlerName}: {exception.Message}";

                activity?.AddException(exception);
                LogHandlerFailed(logger, exception, handlerName, message.Id);
            }
        }

        return failure;
    }

    private async Task<string[]> ResolveHandlerNamesAsync(Type eventType)
    {
        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();

        return [.. DomainEventHandlerInvoker.GetHandlers(scope.ServiceProvider, eventType)
            .Select(handler => handler.GetType().FullName!)];
    }

    private async Task InvokeHandlerAsync(IDomainEvent domainEvent, int index, CancellationToken cancellationToken)
    {
        // A scope of its own: the handler's DbContext and other scoped services are not shared with the others.
        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();

        object handler = DomainEventHandlerInvoker.GetHandlers(scope.ServiceProvider, domainEvent.GetType()).ElementAt(index);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.HandlerTimeoutInSeconds));

        try
        {
            await DomainEventHandlerInvoker.InvokeAsync(handler, domainEvent, timeout.Token);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The handler did not finish within {_options.HandlerTimeoutInSeconds} s and was cancelled.",
                exception);
        }
    }

    private void DeadLetter(OutboxMessage message, DateTime utcNow, string error)
    {
        message.DeadLetteredOnUtc = utcNow;
        message.NextAttemptOnUtc = null;
        message.Error = error;

        LogDeadLetter(logger, message.Id, message.Type, message.Attempts, error);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox handler {Handler} failed for message {OutboxMessageId}")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string handler, Guid outboxMessageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox could not resolve the handlers of message {OutboxMessageId}")]
    private static partial void LogHandlerResolutionFailed(ILogger logger, Exception exception, Guid outboxMessageId);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Outbox message {OutboxMessageId} ({Type}) is a dead letter after {Attempts} attempt(s): {Error}")]
    private static partial void LogDeadLetter(ILogger logger, Guid outboxMessageId, string type, int attempts, string error);
}
