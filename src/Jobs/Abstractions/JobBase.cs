using System.Diagnostics;
using Hangfire;
using Microsoft.Extensions.Logging;
using SharedKernel.Results;

namespace Jobs.Abstractions;

/// <summary>
/// Base for recurring jobs: logs start, end and duration, keeps two executions from overlapping (within the limit
/// below), and turns a failed <see cref="CommandResult"/> into a job failure, retried only when retrying can help.
/// </summary>
/// <remarks>
/// <para>
/// Executions do not overlap as long as each one takes less than the storage's distributed-lock timeout (10
/// minutes, see <see cref="DependencyInjection.CreateStorageOptions"/>). The lock is not renewed while the job runs:
/// past that timeout it is taken to be abandoned, and the next execution takes it over while the first one is still
/// running. A job that may run longer must tolerate a concurrent run, or the timeout must be raised.
/// </para>
/// <para>
/// Declare the retries on the derived class with
/// <c>[AutomaticRetry(Attempts = n, ExceptOn = new[] { typeof(PermanentJobFailureException) })]</c>: without
/// <c>ExceptOn</c>, a job rejected for good would be retried anyway (an architecture test checks it).
/// </para>
/// </remarks>
public abstract partial class JobBase(ILogger logger) : IRecurringJob
{
    // How long an execution waits for the previous one to release the lock; then it fails and is retried.
    private const int ConcurrencyLockTimeoutInSeconds = 600;

    public abstract string Id { get; }

    public abstract string Cron { get; }

    public virtual string Queue => Queues.Default;

    [DisableConcurrentExecution(ConcurrencyLockTimeoutInSeconds)]
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        LogStarted(logger, Id);

        long startedAt = Stopwatch.GetTimestamp();

        await RunAsync(cancellationToken);

        LogFinished(logger, Id, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
    }

    protected abstract Task RunAsync(CancellationToken cancellationToken);

    /// <summary>Throws when the use case failed, so Hangfire records the failure (and retries a transient one).</summary>
    protected void EnsureSuccess(CommandResult result) => result.ThrowIfFailed(Id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {RecurringJobId} started")]
    private static partial void LogStarted(ILogger logger, string recurringJobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {RecurringJobId} finished in {ElapsedMilliseconds:0.0} ms")]
    private static partial void LogFinished(ILogger logger, string recurringJobId, double elapsedMilliseconds);
}
