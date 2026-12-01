using StackExchange.Redis;

namespace Infrastructure.Caching;

/// <summary>
/// The single Redis connection shared by the cache's second level, the backplane and the health check. Opened
/// asynchronously, once (see <see cref="RedisConnectionWarmUp"/>), so no thread ever blocks on Redis.
/// </summary>
internal sealed class RedisConnection : IAsyncDisposable
{
    private readonly Lazy<Task<IConnectionMultiplexer>> _connection;

    public RedisConnection(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);

        // Start even when Redis is not up yet and reconnect in the background; while disconnected, fail each command
        // at once instead of queuing it, so the cache falls back to memory without making requests wait.
        options.AbortOnConnectFail = false;
        options.BacklogPolicy = BacklogPolicy.FailFast;

        _connection = new Lazy<Task<IConnectionMultiplexer>>(() => ConnectAsync(options));
    }

    /// <summary>The connection, once the first attempt to open it has ended — connected or not.</summary>
    public Task<IConnectionMultiplexer> GetAsync() => _connection.Value;

    /// <summary>
    /// The connection once the first attempt to open it has ended; until then, fails at once instead of waiting.
    /// </summary>
    /// <remarks>
    /// For the cache's second level. FusionCache limits a read from Redis to <c>DistributedCacheHardTimeout</c> but
    /// awaits a write with no limit: waiting here for a Redis that accepts connections but does not answer would hold
    /// the request for <c>ConnectTimeout × ConnectRetry</c> (15 s by default). Failing instead, FusionCache skips Redis
    /// for <c>DistributedCacheCircuitBreakerDuration</c> and serves from memory and the database.
    /// </remarks>
    public Task<IConnectionMultiplexer> GetIfOpenedAsync()
    {
        Task<IConnectionMultiplexer> connecting = _connection.Value;

        return connecting.IsCompleted
            ? connecting
            : Task.FromException<IConnectionMultiplexer>(new RedisConnectionException(
                ConnectionFailureType.UnableToConnect,
                CommandFlags.None,
                "Redis is still connecting.",
                innerException: null,
                CommandStatus.Unknown));
    }

    /// <summary>The connection if the first attempt to open it has ended successfully, without waiting for it.</summary>
    public IConnectionMultiplexer? TryGet() =>
        _connection.IsValueCreated && _connection.Value.IsCompletedSuccessfully ? _connection.Value.Result : null;

    public async ValueTask DisposeAsync()
    {
        if (!_connection.IsValueCreated)
        {
            return;
        }

        Task<IConnectionMultiplexer> connecting = _connection.Value;

        if (connecting.IsCompletedSuccessfully)
        {
            IConnectionMultiplexer connection = await connecting;
            await connection.DisposeAsync();
            return;
        }

        // Still trying to connect (Redis not answering): closed as soon as the attempt ends, without waiting for it.
        _ = connecting.ContinueWith(
            static attempt =>
            {
                if (attempt.IsCompletedSuccessfully)
                {
                    attempt.Result.Dispose();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    private static async Task<IConnectionMultiplexer> ConnectAsync(ConfigurationOptions options) =>
        await ConnectionMultiplexer.ConnectAsync(options);
}
