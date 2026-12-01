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
            TimeSpan latency = await connection.GetDatabase().PingAsync();

            return HealthCheckResult.Healthy(data: new Dictionary<string, object> { ["latencyMs"] = latency.TotalMilliseconds });
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            return HealthCheckResult.Degraded("Redis did not answer.", exception);
        }
    }
}
