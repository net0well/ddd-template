using System.Collections.Concurrent;
using System.Diagnostics;
using Application.Abstractions.BackgroundJobs;
using Application.Users.SendWelcomeEmail;
using Hangfire;
using Hangfire.Storage;
using Jobs;
using Jobs.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace IntegrationTests.Jobs;

/// <summary>
/// Runs a real Hangfire server to check what a job that fails for good leaves in the logs and in its trace.
/// </summary>
public sealed class JobObservabilityTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task PermanentFailure_Should_BeLoggedAsAnError_WithTheJobId()
    {
        // Arrange
        var logs = new CapturedLogs();

        // Act
        string jobId = await RunPermanentlyFailingJobAsync(logs);

        // Assert: the handler's rejection is there, with the job's id (Warning: a rejection is an expected outcome)...
        logs.Events.ShouldContain(e => e.Level == LogEventLevel.Warning && HasJobId(e, jobId));

        // ...and the job's failure, once, at Error: Hangfire logs nothing when no retry is planned
        LogEvent error = logs.Events.Where(e => e.Level == LogEventLevel.Error && HasJobId(e, jobId)).ShouldHaveSingleItem();
        error.Exception.ShouldBeOfType<PermanentJobFailureException>();
        error.TraceId.ShouldNotBeNull();
    }

    [Fact]
    public async Task PermanentFailure_Should_BeRecordedOnTheTraceOfTheJob()
    {
        // Arrange
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JobsDiagnostics.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);

        // Act
        string jobId = await RunPermanentlyFailingJobAsync(new CapturedLogs());

        // Assert
        Activity[] spans = [.. stopped.Where(activity => Equals(activity.GetTagItem("job.id"), jobId))];
        spans.ShouldNotBeEmpty();
        spans.ShouldAllBe(span => span.Status == ActivityStatusCode.Error);
        spans.ShouldAllBe(span => span.Events.Any(e =>
            e.Name == "exception" &&
            Equals(e.Tags.FirstOrDefault(tag => tag.Key == "exception.type").Value, typeof(PermanentJobFailureException).FullName)));
    }

    private static bool HasJobId(LogEvent logEvent, string jobId) =>
        logEvent.Properties.TryGetValue("JobId", out LogEventPropertyValue? value) &&
        value is ScalarValue { Value: string id } &&
        id == jobId;

    // A real command through its decorated handler, rejected by its validator: no retry can change that, so the job
    // fails at once.
    private async Task<string> RunPermanentlyFailingJobAsync(ILogEventSink logs)
    {
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Jobs:Server:Enabled", "true");
            builder.UseSetting("Jobs:Server:QueuePollIntervalInSeconds", "1");

            // Serilog reads the sinks registered in the container (ReadFrom.Services).
            builder.ConfigureTestServices(services => services.AddSingleton(logs));
        });

        string jobId = app.Services.GetRequiredService<IJobScheduler>()
            .Enqueue(new SendWelcomeEmailCommand(Guid.Empty, "not-an-email"));

        await WaitForStateAsync(app.Services.GetRequiredService<JobStorage>(), jobId, "Failed");

        return jobId;
    }

    private static async Task WaitForStateAsync(JobStorage storage, string jobId, string expected)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        string? state = null;

        while (DateTime.UtcNow < deadline)
        {
            using (IStorageConnection connection = storage.GetConnection())
            {
                state = connection.GetStateData(jobId)?.Name;
            }

            if (state == expected)
            {
                return;
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        state.ShouldBe(expected);
    }

    private sealed class CapturedLogs : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyCollection<LogEvent> Events => _events;

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}
