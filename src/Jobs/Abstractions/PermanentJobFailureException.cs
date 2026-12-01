using SharedKernel.Notifications;

namespace Jobs.Abstractions;

/// <summary>
/// A job's use case was rejected for a reason another attempt cannot change: invalid input, a broken rule, a missing
/// resource. The job fails at once instead of being retried. Every <c>[AutomaticRetry]</c> in this project lists
/// this type in <c>ExceptOn</c> (an architecture test enforces it).
/// </summary>
public sealed class PermanentJobFailureException(string jobName, IReadOnlyCollection<Notification> notifications)
    : JobExecutionException(jobName, notifications);
