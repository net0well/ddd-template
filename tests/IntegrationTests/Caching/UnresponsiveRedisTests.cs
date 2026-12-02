using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace IntegrationTests.Caching;

public sealed class UnresponsiveRedisTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    // How long Redis stops answering in the tests that pause it: longer than the waits they measure, and shorter than
    // the 4 s without a read after which StackExchange.Redis drops a connection whose commands time out (4 ×
    // asyncTimeout), so every connection outlives the pause and the next tests find Redis as it was.
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(3.5);

    [Fact]
    public async Task Health_Should_AnswerQuicklyAsDegraded_WhenRedisIsConnectedButNotAnswering()
    {
        // Arrange: an instance of its own, connected to Redis and warmed up
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(_ => { });
        HttpClient client = instance.CreateClient();
        (await GetHealthAsync(client)).Redis.ShouldBe("Healthy");

        await using ConnectionMultiplexer admin = await ConnectAsAdminAsync();
        await PauseRedisAsync(admin);

        try
        {
            // Act
            var stopwatch = Stopwatch.StartNew();
            (string status, string redis) = await GetHealthAsync(client);
            stopwatch.Stop();

            // Assert: within a readiness probe's usual 1 s timeout, and degraded rather than down
            stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
            status.ShouldBe("Degraded");
            redis.ShouldBe("Degraded");
        }
        finally
        {
            await WaitForTheEndOfThePauseAsync(admin);
        }
    }

    [Fact]
    public async Task CacheRemove_Should_GiveUpOnRedisQuickly_WhenRedisIsConnectedButNotAnswering()
    {
        // Arrange: an instance of its own, since the failure makes its cache skip Redis for a while
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(_ => { });
        HybridCache cache = instance.Services.GetRequiredService<HybridCache>();
        string key = $"pause-probe-{Guid.NewGuid()}";
        await cache.SetAsync(key, "cached", cancellationToken: TestContext.Current.CancellationToken);

        await using ConnectionMultiplexer admin = await ConnectAsAdminAsync();
        await PauseRedisAsync(admin);

        try
        {
            // Act: every update and delete of a to-do removes its cached copy like this
            var stopwatch = Stopwatch.StartNew();
            await cache.RemoveAsync(key, TestContext.Current.CancellationToken);
            stopwatch.Stop();

            // Assert: the client's 1 s timeout ends the wait, not the whole pause (nor its 5 s default). The client
            // checks timeouts on its 1 s heartbeat, so the wait ends 1 to 2 s after the command was sent.
            stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2.5));
        }
        finally
        {
            await WaitForTheEndOfThePauseAsync(admin);
        }
    }

    [Fact]
    public async Task AnUnresponsiveRedis_Should_NeitherHoldNorFailTheRequests()
    {
        // Arrange: a Redis that accepts connections but never answers (overloaded, or behind a dropping firewall)
        using var silentRedis = new TcpListener(IPAddress.Loopback, 0);
        silentRedis.Start();
        var connections = new List<TcpClient>();
        CancellationToken stop = TestContext.Current.CancellationToken;
        _ = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    connections.Add(await silentRedis.AcceptTcpClientAsync(stop));
                }
            },
            stop);

        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        Guid todoId = await ReadDataAsync<Guid>(await HttpClient.PostAsJsonAsync(
            "api/v1/todos",
            new { description = "Served without Redis", priority = 1 },
            TestContext.Current.CancellationToken));

        int port = ((IPEndPoint)silentRedis.LocalEndpoint).Port;
        await using WebApplicationFactory<Program> instance = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ConnectionStrings:Cache", $"127.0.0.1:{port}"));
        HttpClient client = instance.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        // Act: a cached read, while the connection to Redis is still trying (ConnectTimeout × ConnectRetry = 15 s)
        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response = await client.GetAsync($"api/v1/todos/{todoId}", TestContext.Current.CancellationToken);
        stopwatch.Stop();

        // Assert: served from the database at once — waiting for the connection used to hold this request for 15 s
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(3));

        HttpResponseMessage health = await client.GetAsync("health", TestContext.Current.CancellationToken);
        using var report = JsonDocument.Parse(await health.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        report.RootElement.GetProperty("status").GetString().ShouldBe("Degraded");
        report.RootElement.GetProperty("entries").GetProperty("redis").GetProperty("status").GetString().ShouldBe("Degraded");
    }

    private static async Task<(string Status, string Redis)> GetHealthAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.GetAsync("health", TestContext.Current.CancellationToken);
        using var report = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        return (
            report.RootElement.GetProperty("status").GetString()!,
            report.RootElement.GetProperty("entries").GetProperty("redis").GetProperty("status").GetString()!);
    }

    // Redis keeps every connection open but answers no command until the pause ends: an overloaded server, or one
    // stalled by a slow command, as seen by its clients.
    private static async Task PauseRedisAsync(ConnectionMultiplexer admin) =>
        await admin.GetServer(admin.GetEndPoints()[0])
            .ExecuteAsync("CLIENT", "PAUSE", (long)Pause.TotalMilliseconds, "ALL");

    // Answered only once the pause is over, so the next tests find Redis answering again.
    private static async Task WaitForTheEndOfThePauseAsync(ConnectionMultiplexer admin) =>
        await admin.GetDatabase().PingAsync();

    private async Task<ConnectionMultiplexer> ConnectAsAdminAsync()
    {
        string redis = Factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:Cache"]!;

        return await ConnectionMultiplexer.ConnectAsync($"{redis},allowAdmin=true");
    }
}
