using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace Infrastructure.Caching;

/// <summary>
/// Degraded, never unhealthy, when Redis is unreachable: the API keeps working with each instance's memory cache,
/// but the instances no longer share cached values nor evict each other's stale copies.
/// </summary>
internal sealed class RedisHealthCheck(RedisConnection redis) : IHealthCheck
{
    private const string Unreachable = "Redis is unreachable: caching per instance, without the backplane.";

    // A Redis that is connected but not answering would otherwise hold the probe until the client's own timeout,
    // past the 1 s within which readiness probes usually expect an answer.
    private static readonly TimeSpan PingTimeout = TimeSpan.FromMilliseconds(500);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        // Never waits for the connection to open: a probe must answer quickly.
        Task<IConnectionMultiplexer> connecting = redis.GetAsync();

        if (!connecting.IsCompleted)
        {
            return HealthCheckResult.Degraded("Redis is still connecting: caching per instance, without the backplane.");
        }

        IConnectionMultiplexer? connection = redis.TryGet();

        if (connection is not { IsConnected: true })
        {
            return HealthCheckResult.Degraded(Unreachable, connecting.Exception);
        }

        try
        {
            // The client takes no cancellation token: the wait is bounded here instead. A PING given up on still ends
            // on its own, answered or timed out by the client.
            TimeSpan latency = await connection.GetDatabase().PingAsync().WaitAsync(PingTimeout, cancellationToken);

            return HealthCheckResult.Healthy(data: new Dictionary<string, object> { ["latencyMs"] = latency.TotalMilliseconds });
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            return HealthCheckResult.Degraded("Redis did not answer.", exception);
        }
    }
}
