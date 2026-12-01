using SharedKernel.Notifications;
using SharedKernel.Results;

namespace Jobs.Abstractions;

internal static class JobResultExtensions
{
    /// <summary>
    /// Turns a failed result into the exception Hangfire expects: retried when every notification is transient (an
    /// unexpected Failure, a Conflict with a concurrent change), failed at once otherwise, since invalid input or a
    /// broken rule fails the same way on every attempt.
    /// </summary>
    public static void ThrowIfFailed(this CommandResult result, string jobName)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Success)
        {
            return;
        }

        if (result.Notifications.All(notification => notification.Type is NotificationType.Failure or NotificationType.Conflict))
        {
            throw new JobExecutionException(jobName, result.Notifications);
        }

        throw new PermanentJobFailureException(jobName, result.Notifications);
    }
}
