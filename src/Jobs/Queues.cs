namespace Jobs;

/// <summary>
/// Hangfire queues. With the PostgreSQL storage, a worker takes the next job from the queue whose name sorts first
/// (its fetch query orders by queue name): the name gives a queue its priority, not its place in <see cref="All"/>.
/// <c>default</c> sorts before <c>maintenance</c>, so housekeeping waits while there is other work.
/// </summary>
public static class Queues
{
    public const string Default = "default";

    /// <summary>Housekeeping that can wait (cleanups, purges).</summary>
    public const string Maintenance = "maintenance";

    internal static readonly string[] All = [Default, Maintenance];
}
