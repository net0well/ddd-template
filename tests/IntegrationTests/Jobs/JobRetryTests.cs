using Application.Abstractions.BackgroundJobs;
using Application.Abstractions.Messaging;
using Application.Users.SendWelcomeEmail;
using Hangfire;
using Hangfire.Storage;
using Jobs.Commands;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel.Notifications;
using SharedKernel.Results;

namespace IntegrationTests.Jobs;

/// <summary>
/// Runs a real Hangfire server to check what happens to a failed job: retried when the failure is transient, failed
/// at once when no retry can change the outcome.
/// </summary>
public sealed class JobRetryTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task PermanentFailure_Should_FailTheJob_WithoutSchedulingARetry()
    {
        // Act
        string state = await RunProbeAsync(transient: false);

        // Assert
        state.ShouldBe("Failed");
    }

    [Fact]
    public async Task TransientFailure_Should_ScheduleARetry()
    {
        // Act
        string state = await RunProbeAsync(transient: true);

        // Assert
        state.ShouldBe("Scheduled");
    }

    [Fact]
    public void Schedule_Should_DelayTheCommand()
    {
        // Act
        string jobId = Factory.Services.GetRequiredService<IJobScheduler>()
            .Schedule(new SendWelcomeEmailCommand(Guid.CreateVersion7(), UniqueEmail()), TimeSpan.FromHours(1));

        // Assert
        using IStorageConnection connection = Factory.Services.GetRequiredService<JobStorage>().GetConnection();
        connection.GetStateData(jobId).Name.ShouldBe("Scheduled");
        connection.GetJobData(jobId).Job.Type.ShouldBe(typeof(CommandJob<SendWelcomeEmailCommand>));
    }

    private async Task<string> RunProbeAsync(bool transient)
    {
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Jobs:Server:Enabled", "true");
            builder.UseSetting("Jobs:Server:QueuePollIntervalInSeconds", "1");
            builder.ConfigureTestServices(services =>
                services.AddScoped<ICommandHandler<JobProbeCommand>, JobProbeCommandHandler>());
        });

        string jobId = app.Services.GetRequiredService<IJobScheduler>().Enqueue(new JobProbeCommand(transient));

        return await WaitForOutcomeAsync(app.Services.GetRequiredService<JobStorage>(), jobId);
    }

    // The state the first attempt leaves the job in: Scheduled when a retry was planned, Failed otherwise.
    private static async Task<string> WaitForOutcomeAsync(JobStorage storage, string jobId)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            string? state;

            using (IStorageConnection connection = storage.GetConnection())
            {
                state = connection.GetStateData(jobId)?.Name;
            }

            if (state is "Failed" or "Scheduled" || DateTime.UtcNow > deadline)
            {
                return state ?? "None";
            }

            await Task.Delay(200);
        }
    }
}

public sealed record JobProbeCommand(bool Transient) : ICommand;

internal sealed class JobProbeCommandHandler : ICommandHandler<JobProbeCommand>
{
    public Task<CommandResult> Handle(JobProbeCommand command, CancellationToken cancellationToken) =>
        Task.FromResult(command.Transient
            ? CommandResult.Fail(Notification.Failure("Probe.Transient", "Falha temporária simulada."))
            : CommandResult.Fail(Notification.Validation("Probe.Invalid", "Entrada inválida simulada.")));
}
