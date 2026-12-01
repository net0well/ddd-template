using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Caching;

public sealed class CacheCoherenceTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private sealed record TodoDto(Guid Id, string Description);

    [Fact]
    public async Task AChangeOnOneInstance_Should_EvictTheCopyCachedByAnother()
    {
        // Arrange: a second instance behind the same load balancer, with its own memory cache
        (_, AccessTokens tokens) = await RegisterAndLoginAsync();
        Authenticate(tokens.AccessToken);
        await using WebApplicationFactory<Program> otherInstance = Factory.WithWebHostBuilder(_ => { });
        HttpClient otherClient = otherInstance.CreateClient();
        otherClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        HttpResponseMessage created = await HttpClient.PostAsJsonAsync(
            "api/v1/todos",
            new { description = "Before", priority = 1 },
            TestContext.Current.CancellationToken);
        Guid todoId = await ReadDataAsync<Guid>(created);
        string path = $"api/v1/todos/{todoId}";

        // The other instance now keeps the item in memory
        (await GetDescriptionAsync(otherClient, path)).ShouldBe("Before");

        // Act: changed through this instance
        HttpResponseMessage updated = await HttpClient.PutAsJsonAsync(
            path,
            new { description = "After" },
            TestContext.Current.CancellationToken);
        updated.EnsureSuccessStatusCode();

        // Assert: the backplane reaches the other instance (asynchronously, through Redis pub/sub); without it, the
        // other instance would serve "Before" until its copy expired
        string description = await WaitForAsync(
            () => GetDescriptionAsync(otherClient, path),
            value => value == "After",
            TimeSpan.FromSeconds(5));
        description.ShouldBe("After");
    }

    [Fact]
    public async Task ACacheMiss_Should_RunTheFactoryInsideTheTraceOfTheCaller()
    {
        // Arrange
        HybridCache cache = Factory.Services.GetRequiredService<HybridCache>();
        using var caller = new Activity("caller");
        caller.Start();
        Activity? insideFactory = null;

        // Act
        await cache.GetOrCreateAsync(
            $"trace-probe-{Guid.NewGuid()}",
            _ =>
            {
                insideFactory = Activity.Current;
                return ValueTask.FromResult(1);
            },
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert: the queries of a cache miss belong to the request that caused it (same trace, logs with its trace id)
        insideFactory.ShouldNotBeNull();
        insideFactory.TraceId.ShouldBe(caller.TraceId);
    }

    private static async Task<string> GetDescriptionAsync(HttpClient client, string path) =>
        (await ReadDataAsync<TodoDto>(await client.GetAsync(path, TestContext.Current.CancellationToken))).Description;

    private static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> isExpected, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        T value = await read();

        while (!isExpected(value) && stopwatch.Elapsed < timeout)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            value = await read();
        }

        return value;
    }
}
