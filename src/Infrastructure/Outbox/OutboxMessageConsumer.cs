namespace Infrastructure.Outbox;

/// <summary>
/// Records that a handler already processed a message, so a retry does not run it again. The handler is identified
/// by its full type name: renaming a handler class makes it run again for messages still being retried.
/// </summary>
internal sealed class OutboxMessageConsumer
{
    public Guid OutboxMessageId { get; init; }

    public string Handler { get; init; } = string.Empty;
}
