using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Hangfire;
using Hangfire.PostgreSql;
using Hangfire.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Serilog.Core;
using Serilog.Events;

namespace IntegrationTests.Jobs;

/// <summary>
/// A process that runs jobs starts while the database is down, and schedules its recurring jobs once it is up.
/// </summary>
/// <remarks>
/// <c>Jobs:PrepareSchemaIfNecessary</c> is off here. With it on and the database down, Hangfire.PostgreSql itself
/// retries preparing its schema (6 attempts, 31 s of waits) before going on without it, and its server cannot stop
/// within the host's shutdown timeout while its workers are in those retries: delays of the library, not what these
/// tests check.
/// </remarks>
public sealed class JobsStartupTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task Startup_Should_NotDependOnTheDatabase_WhenThisProcessRunsJobs()
    {
        // Arrange: a database that nobody listens to
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Database", DatabaseOn(UnusedPort()));
            builder.UseSetting("Jobs:Server:Enabled", "true");
            builder.UseSetting("Jobs:PrepareSchemaIfNecessary", "false");
        });

        // Act
        HttpResponseMessage response = await app.CreateClient().GetAsync("health/live", TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RecurringJobs_Should_BeScheduled_OnceTheDatabaseIsUp()
    {
        // Arrange: a schema of its own, so that only this process schedules recurring jobs in it
        const string Schema = "hangfire_startup";
        await using (var connection = new NpgsqlConnection(DatabaseConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            PostgreSqlObjectsInstaller.Install(connection, Schema);
        }

        int port = UnusedPort();
        await using var database = new DatabaseRelay(port, new NpgsqlConnectionStringBuilder(DatabaseConnectionString()));
        var logs = new CapturedLogs();

        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Database", DatabaseOn(port));
            builder.UseSetting("Jobs:Server:Enabled", "true");
            builder.UseSetting("Jobs:Schema", Schema);
            builder.UseSetting("Jobs:PrepareSchemaIfNecessary", "false");
            builder.ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(logs));
        });

        // The application starts while the database is down, and fails to schedule the recurring jobs
        JobStorage storage = app.Services.GetRequiredService<JobStorage>();
        await WaitUntilAsync(() => logs.Events.Any(e =>
            e.Level == LogEventLevel.Error &&
            e.Properties.TryGetValue("SourceContext", out LogEventPropertyValue? source) &&
            source is ScalarValue { Value: "Jobs.Recurring.RecurringJobsSynchronizer" }));

        // Act: the database comes up
        database.Open();

        // Assert: a later attempt schedules them
        await WaitUntilAsync(() => RecurringJobIds(storage).Count == 2);
        RecurringJobIds(storage).ShouldBe(["purge-expired-idempotency-keys", "purge-expired-refresh-tokens"], ignoreOrder: true);
    }

    private string DatabaseConnectionString() =>
        Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Database")!;

    // The test database's credentials, on another port; a short connection timeout keeps a failed attempt short.
    private string DatabaseOn(int port) =>
        new NpgsqlConnectionStringBuilder(DatabaseConnectionString()) { Host = "127.0.0.1", Port = port, Timeout = 2 }
            .ConnectionString;

    private static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static List<string> RecurringJobIds(JobStorage storage)
    {
        using IStorageConnection connection = storage.GetConnection();

        return [.. connection.GetRecurringJobs().Select(job => job.Id)];
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);

        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the condition was not met in time");

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    private sealed class CapturedLogs : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IEnumerable<LogEvent> Events => _events;

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }

    /// <summary>
    /// A database that is down — its port refuses connections — until <see cref="Open"/>, and then relays the
    /// connections to the test database.
    /// </summary>
    private sealed class DatabaseRelay(int port, NpgsqlConnectionStringBuilder target) : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, port);
        private readonly CancellationTokenSource _closing = new();
        private Task _relaying = Task.CompletedTask;

        public void Open()
        {
            _listener.Start();
            _relaying = AcceptAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _closing.CancelAsync();
            await _relaying;
            _listener.Dispose();
            _closing.Dispose();
        }

        private async Task AcceptAsync()
        {
            var connections = new List<Task>();

            try
            {
                while (true)
                {
                    connections.Add(RelayAsync(await _listener.AcceptTcpClientAsync(_closing.Token)));
                }
            }
            catch (OperationCanceledException)
            {
                // Closing: the open connections end with it.
            }

            await Task.WhenAll(connections);
        }

        private async Task RelayAsync(TcpClient client)
        {
            using (client)
            using (var database = new TcpClient())
            {
                try
                {
                    await database.ConnectAsync(target.Host!, target.Port, _closing.Token);
                    NetworkStream fromClient = client.GetStream();
                    NetworkStream fromDatabase = database.GetStream();

                    await Task.WhenAll(
                        fromClient.CopyToAsync(fromDatabase, _closing.Token),
                        fromDatabase.CopyToAsync(fromClient, _closing.Token));
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException)
                {
                    // The connection was closed by either side, or by the relay closing.
                }
            }
        }
    }
}
