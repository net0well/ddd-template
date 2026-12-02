using System.Diagnostics;
using Application.Abstractions.Data;
using Application.Abstractions.Diagnostics;
using Application.Abstractions.Messaging;
using Microsoft.Extensions.Logging;
using SharedKernel.Notifications;
using SharedKernel.Results;

namespace Application.Abstractions.Decorators;

/// <summary>
/// Outermost decorator: one span, one duration measurement and one log line per command or query, and a
/// <c>RequestName</c> on everything logged while the handler runs.
/// </summary>
/// <remarks>
/// Success is logged as Debug: the request log, the span and the metric already record it, and at Information it would
/// double the log volume. Notifications are logged as Warning (Error when one is a Failure). Exceptions are recorded
/// on the span and in the metric and rethrown untouched; they are logged once, by whoever handles them (the API's
/// exception handler, Hangfire, the outbox). A cancellation requested by the caller is <c>cancelled</c>, not an error.
/// A <see cref="DataConflictException"/> (another request saved a conflicting change first: "reload and try again")
/// is <c>rejected</c> and logged as Warning, like a notification, and rethrown for the caller to answer (the API, 409).
/// </remarks>
internal static partial class InstrumentationDecorator
{
    private const string CommandKind = "command";
    private const string QueryKind = "query";
    private const string RejectedOutcome = "rejected";
    private const string FailureOutcome = "failure";
    private const string CancelledOutcome = "cancelled";

    private const string NotificationsMessage =
        "{RequestName} completed with {NotificationCount} notification(s) in {ElapsedMilliseconds:0.0} ms: {@Notifications}";

    private static readonly Func<ILogger, string, IDisposable?> RequestScope =
        LoggerMessage.DefineScope<string>("{RequestName}");

    // Defined by hand, not with [LoggerMessage]: the source generator drops the '@' of {@Notifications}, which tells
    // Serilog to keep each notification structured (Key, Message, Type) instead of flattening it to text — the
    // difference between querying notifications in Loki and grepping them.
    private static readonly Action<ILogger, string, int, double, IReadOnlyCollection<Notification>, Exception?> LogRejected =
        LoggerMessage.Define<string, int, double, IReadOnlyCollection<Notification>>(
            LogLevel.Warning,
            new EventId(2, "RequestRejected"),
            NotificationsMessage);

    private static readonly Action<ILogger, string, int, double, IReadOnlyCollection<Notification>, Exception?> LogFailed =
        LoggerMessage.Define<string, int, double, IReadOnlyCollection<Notification>>(
            LogLevel.Error,
            new EventId(3, "RequestFailed"),
            NotificationsMessage);

    internal sealed class CommandHandler<TCommand, TResponse>(
        ICommandHandler<TCommand, TResponse> innerHandler,
        ApplicationMetrics metrics,
        ILogger<CommandHandler<TCommand, TResponse>> logger)
        : ICommandHandler<TCommand, TResponse>
        where TCommand : ICommand<TResponse>
    {
        public Task<CommandResult<TResponse>> Handle(TCommand command, CancellationToken cancellationToken) =>
            InstrumentAsync(
                (Handler: innerHandler, Command: command),
                static (state, token) => state.Handler.Handle(state.Command, token),
                typeof(TCommand).Name,
                CommandKind,
                metrics,
                logger,
                cancellationToken);
    }

    internal sealed class CommandBaseHandler<TCommand>(
        ICommandHandler<TCommand> innerHandler,
        ApplicationMetrics metrics,
        ILogger<CommandBaseHandler<TCommand>> logger)
        : ICommandHandler<TCommand>
        where TCommand : ICommand
    {
        public Task<CommandResult> Handle(TCommand command, CancellationToken cancellationToken) =>
            InstrumentAsync(
                (Handler: innerHandler, Command: command),
                static (state, token) => state.Handler.Handle(state.Command, token),
                typeof(TCommand).Name,
                CommandKind,
                metrics,
                logger,
                cancellationToken);
    }

    internal sealed class QueryHandler<TQuery, TResponse>(
        IQueryHandler<TQuery, TResponse> innerHandler,
        ApplicationMetrics metrics,
        ILogger<QueryHandler<TQuery, TResponse>> logger)
        : IQueryHandler<TQuery, TResponse>
        where TQuery : IQuery<TResponse>
    {
        public Task<CommandResult<TResponse>> Handle(TQuery query, CancellationToken cancellationToken) =>
            InstrumentAsync(
                (Handler: innerHandler, Query: query),
                static (state, token) => state.Handler.Handle(state.Query, token),
                typeof(TQuery).Name,
                QueryKind,
                metrics,
                logger,
                cancellationToken);
    }

    // The state travels as a value tuple and the delegates are static: no closure is allocated per request.
    private static async Task<TResult> InstrumentAsync<TState, TResult>(
        TState state,
        Func<TState, CancellationToken, Task<TResult>> handle,
        string requestName,
        string requestKind,
        ApplicationMetrics metrics,
        ILogger logger,
        CancellationToken cancellationToken)
        where TResult : CommandResult
    {
        using Activity? activity = ApplicationDiagnostics.ActivitySource.StartActivity(requestName);
        activity?.SetTag("request.name", requestName);
        activity?.SetTag("request.kind", requestKind);

        using IDisposable? scope = RequestScope(logger, requestName);

        long startedAt = Stopwatch.GetTimestamp();

        try
        {
            TResult result = await handle(state, cancellationToken);

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startedAt);
            string outcome = Outcome(result);

            metrics.RecordRequest(requestName, requestKind, outcome, elapsed);
            activity?.SetTag("request.outcome", outcome);

            if (result.Success)
            {
                LogSucceeded(logger, requestName, elapsed.TotalMilliseconds);
                return result;
            }

            // Notifications are expected outcomes (bad input, broken rule): only a Failure marks the span as an error.
            if (outcome == FailureOutcome)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                LogFailed(logger, requestName, result.Notifications.Count, elapsed.TotalMilliseconds, result.Notifications, null);
            }
            else
            {
                LogRejected(logger, requestName, result.Notifications.Count, elapsed.TotalMilliseconds, result.Notifications, null);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller gave up (the client disconnected, the host is stopping): not a fault of the handler, so no
            // error on the span and nothing that would feed an error-rate alert.
            metrics.RecordRequest(requestName, requestKind, CancelledOutcome, Stopwatch.GetElapsedTime(startedAt));
            activity?.SetTag("request.outcome", CancelledOutcome);
            throw;
        }
        catch (DataConflictException exception)
        {
            // Another request saved a conflicting change first: an expected outcome, so nothing that would feed an
            // error-rate alert.
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startedAt);

            metrics.RecordRequest(requestName, requestKind, RejectedOutcome, elapsed);
            activity?.SetTag("request.outcome", RejectedOutcome);
            LogConflict(logger, requestName, elapsed.TotalMilliseconds, exception.Message);
            throw;
        }
        catch (Exception exception)
        {
            metrics.RecordRequest(requestName, requestKind, "exception", Stopwatch.GetElapsedTime(startedAt));
            activity?.SetTag("request.outcome", "exception");
            activity?.AddException(exception);
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw;
        }
    }

    private static string Outcome(CommandResult result)
    {
        if (result.Success)
        {
            return "success";
        }

        return result.Notifications.Any(notification => notification.Type == NotificationType.Failure)
            ? FailureOutcome
            : RejectedOutcome;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "{RequestName} succeeded in {ElapsedMilliseconds:0.0} ms")]
    private static partial void LogSucceeded(ILogger logger, string requestName, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "{RequestName} was rejected by a data conflict in {ElapsedMilliseconds:0.0} ms: {Reason}")]
    private static partial void LogConflict(ILogger logger, string requestName, double elapsedMilliseconds, string reason);
}
