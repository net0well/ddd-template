using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Infrastructure.Caching;

/// <summary>
/// Opens the Redis connection while the app starts, so the cache finds it open from the first request: until then the
/// cache skips Redis, and this instance would neither share what it caches nor clear the copies kept in Redis.
/// </summary>
/// <remarks>
/// Waits <see cref="MaxWait"/> at most. Past that, the app starts with a per-instance memory cache and the connection
/// keeps trying in the background; <c>/health</c> reports Redis as Degraded meanwhile.
/// </remarks>
internal sealed partial class RedisConnectionWarmUp(RedisConnection redis, ILogger<RedisConnectionWarmUp> logger) : IHostedService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            IConnectionMultiplexer connection = await redis.GetAsync().WaitAsync(MaxWait, cancellationToken);

            if (!connection.IsConnected)
            {
                LogStartingWithoutRedis(logger);
            }
        }
        catch (TimeoutException)
        {
            LogStartingWithoutRedis(logger);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Redis is unreachable: starting with a per-instance memory cache while the connection keeps retrying")]
    private static partial void LogStartingWithoutRedis(ILogger logger);
}
