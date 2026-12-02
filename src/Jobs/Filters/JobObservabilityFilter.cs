using System.Diagnostics;
using Hangfire.Server;
using Jobs.Abstractions;
using Microsoft.Extensions.Logging;

namespace Jobs.Filters;

/// <summary>
/// Gives every job execution its own trace (database calls become its children) and adds <c>JobId</c> and
/// <c>JobType</c> to the logs written while it runs. A failure is recorded on the trace; a failure that will not be
/// retried is also logged here, at Error, because Hangfire logs nothing in that case.
/// </summary>
/// <remarks>
/// Hangfire logs a retry (Warning) and the last failed attempt (Error) itself, but after this filter has closed the
/// job's scope and trace: those lines carry the job id in their text only.
/// </remarks>
internal sealed partial class JobObservabilityFilter(ILoggerFactory loggerFactory) : IServerFilter
{
    private const string ActivityKey = "Jobs.Activity";
    private const string ScopeKey = "Jobs.LoggingScope";

    private readonly ILogger _logger = loggerFactory.CreateLogger<JobObservabilityFilter>();

    public void OnPerforming(PerformingContext context)
    {
        string jobId = context.BackgroundJob.Id;
        string jobType = JobsDiagnostics.DisplayName(context.BackgroundJob.Job.Type);

        // Synchronous on purpose: the Activity and the log scope (AsyncLocal) flow into the job that runs next.
        Activity? activity = JobsDiagnostics.ActivitySource.StartActivity($"job {jobType}", ActivityKind.Internal);
        activity?.SetTag("job.id", jobId);
        activity?.SetTag("job.type", jobType);

        context.Items[ActivityKey] = activity;
        context.Items[ScopeKey] = _logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = jobId,
            ["JobType"] = jobType
        });
    }

    public void OnPerformed(PerformedContext context)
    {
        // Hangfire hands the filters what the job threw wrapped in a JobPerformanceException.
        Exception? exception = context.Exception is JobPerformanceException { InnerException: { } thrown }
            ? thrown
            : context.Exception;

        // Logged before the scope closes, so it carries the job's id and trace. AutomaticRetry logs nothing for the
        // exceptions in its ExceptOn: without this, a job that fails for good would leave a Warning at most.
        if (exception is PermanentJobFailureException)
        {
            LogFailedWithoutRetry(
                _logger,
                context.BackgroundJob.Id,
                JobsDiagnostics.DisplayName(context.BackgroundJob.Job.Type),
                exception);
        }

        if (context.Items.TryGetValue(ScopeKey, out object? scope) && scope is IDisposable disposable)
        {
            disposable.Dispose();
        }

        if (context.Items.TryGetValue(ActivityKey, out object? value) && value is Activity activity)
        {
            if (exception is not null)
            {
                activity.AddException(exception);
                activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            }

            activity.Dispose();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId} ({JobType}) failed and will not be retried")]
    private static partial void LogFailedWithoutRetry(ILogger logger, string jobId, string jobType, Exception exception);
}
