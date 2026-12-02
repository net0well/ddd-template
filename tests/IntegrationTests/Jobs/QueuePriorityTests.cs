using System.Collections.Concurrent;
using Hangfire;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Jobs;

/// <summary>Which queue a worker serves first, with the PostgreSQL storage.</summary>
public sealed class QueuePriorityTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task Worker_Should_ServeTheQueuesInTheOrderOfTheirNames_NotInTheOrderTheServerListsThem()
    {
        // Arrange: jobs already waiting in two queues, enqueued alternately, before any server serves them
        IBackgroundJobClient client = Factory.Services.GetRequiredService<IBackgroundJobClient>();
        string run = Guid.NewGuid().ToString("N");

        client.Create(() => QueueProbe.Record(run, "b1"), new EnqueuedState("queue-b"));
        client.Create(() => QueueProbe.Record(run, "a1"), new EnqueuedState("queue-a"));
        client.Create(() => QueueProbe.Record(run, "b2"), new EnqueuedState("queue-b"));
        client.Create(() => QueueProbe.Record(run, "a2"), new EnqueuedState("queue-a"));

        // Act: a single worker runs them one at a time, in the order it fetches them; its server lists queue-b first.
        // Its own activator: Hangfire's global one belongs to the last test host built, which may be disposed by now.
        using var server = new BackgroundJobServer(
            new BackgroundJobServerOptions { Queues = ["queue-b", "queue-a"], WorkerCount = 1, Activator = new JobActivator() },
            Factory.Services.GetRequiredService<JobStorage>());

        await WaitUntilAsync(() => QueueProbe.Recorded(run).Count == 4);
        server.SendStop();
        await server.WaitForShutdownAsync(TestContext.Current.CancellationToken);

        // Assert: queue-a, whose name sorts first, is emptied first
        QueueProbe.Recorded(run).ShouldBe(["a1", "a2", "b1", "b2"]);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);

        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the jobs did not run in time");

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>A job that records that it ran (Hangfire invokes it by its public method).</summary>
public static class QueueProbe
{
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<string>> Runs = new();

    public static void Record(string run, string label) => Runs.GetOrAdd(run, _ => new ConcurrentQueue<string>()).Enqueue(label);

    public static List<string> Recorded(string run) => [.. Runs.GetOrAdd(run, _ => new ConcurrentQueue<string>())];
}
