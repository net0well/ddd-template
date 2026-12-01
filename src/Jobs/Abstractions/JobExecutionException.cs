using SharedKernel.Notifications;

namespace Jobs.Abstractions;

/// <summary>
/// A job's use case returned notifications that a new attempt may clear (a Failure or a Conflict). Thrown on purpose:
/// it is how Hangfire marks the attempt as failed and schedules a retry.
/// </summary>
public class JobExecutionException : Exception
{
    public JobExecutionException(string jobName, IReadOnlyCollection<Notification> notifications)
        : base($"{jobName} failed: {string.Join("; ", notifications)}")
    {
        Notifications = notifications;
    }

    public IReadOnlyCollection<Notification> Notifications { get; }
}
