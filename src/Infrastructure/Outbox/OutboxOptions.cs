using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Outbox;

/// <summary>Bound from the <c>Outbox</c> section and validated at startup.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>Whether this process delivers outbox messages. Events are always written to the outbox.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Wait between polls when there is nothing to process. A full batch is followed by the next one at once.</summary>
    [Range(50, 60_000)]
    public int PollingIntervalInMilliseconds { get; init; } = 1_000;

    [Range(1, 1_000)]
    public int BatchSize { get; init; } = 50;

    /// <summary>
    /// After this many failed attempts a message stops being retried (dead letter). The wait between attempts doubles
    /// from 2 s up to 5 minutes, so the default (10) keeps retrying for about 13 minutes: a short outage of a
    /// downstream service does not turn every message into a dead letter.
    /// </summary>
    [Range(1, 100)]
    public int MaxAttempts { get; init; } = 10;

    /// <summary>
    /// How long a message of an unknown event type keeps being retried (every minute, without counting attempts)
    /// before it becomes a dead letter. During a rolling deploy an instance still on the previous version does not know
    /// the events added by the new one and leaves their messages to the instances that do: keep it longer than a
    /// deploy. 0 makes such a message a dead letter at once.
    /// </summary>
    [Range(0, 10_080)]
    public int UnknownEventTypeGracePeriodInMinutes { get; init; } = 60;

    /// <summary>Processed messages older than this are deleted.</summary>
    [Range(1, 365)]
    public int RetentionInDays { get; init; } = 7;

    /// <summary>
    /// A handler still running after this long is cancelled and counts as a failed attempt. The rows of the batch stay
    /// locked while handlers run, so slow work belongs in a background job, not in a domain event handler.
    /// </summary>
    [Range(1, 300)]
    public int HandlerTimeoutInSeconds { get; init; } = 30;
}
