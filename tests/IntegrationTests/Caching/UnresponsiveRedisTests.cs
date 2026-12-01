using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IntegrationTests.Caching;

public sealed class UnresponsiveRedisTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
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
}
