using Domain.Users;
using Infrastructure.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SharedKernel.Events;

namespace IntegrationTests.Outbox;

/// <summary>
/// The host stopping in the middle of a batch: what the handlers completed is kept, so they do not run again after
/// the restart, and the message they did not finish stays pending without counting an attempt.
/// </summary>
public sealed class OutboxShutdownTests(IntegrationTestWebAppFactory factory) : OutboxTestBase(factory)
{
    [Fact]
    public async Task Shutdown_Should_KeepWhatTheBatchCompleted_AndLeaveTheInterruptedMessagePending()
    {
        // Arrange: the host starts stopping while a handler is busy with the second of two messages
        using var shutdown = new SimulatedShutdown();
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(shutdown);
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, StoppingHandler>();
            }));
        await ProcessOutboxAsync(app.Services);
        Guid first = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;
        Guid second = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;
        shutdown.StopWhileHandling = second;

        // Act
        using (IServiceScope scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxBatchProcessor>().ProcessAsync(shutdown.StoppingToken);
        }

        OutboxMessage delivered = await GetRegistrationMessageAsync(app.Services, first);
        OutboxMessage interrupted = await GetRegistrationMessageAsync(app.Services, second);
        List<string> completedHandlers = await ConsumersOfAsync(interrupted.Id);

        // After the restart, only the handler that did not finish runs
        await ProcessOutboxAsync(app.Services);

        // Assert
        delivered.ProcessedOnUtc.ShouldNotBeNull();

        interrupted.ProcessedOnUtc.ShouldBeNull();
        interrupted.Attempts.ShouldBe(0);
        interrupted.NextAttemptOnUtc.ShouldBeNull();
        interrupted.Error.ShouldBeNull();
        completedHandlers.ShouldBe([WelcomeEmailHandler]);

        (await GetRegistrationMessageAsync(app.Services, second)).ProcessedOnUtc.ShouldNotBeNull();
        WelcomeEmailsEnqueued(first).ShouldBe(1);
        WelcomeEmailsEnqueued(second).ShouldBe(1);
    }

    [Fact]
    public async Task Processor_Should_StopCleanly_WhileAHandlerIsRunning()
    {
        // Arrange: the background processor itself, with a handler still running when the host stops
        var running = new RunningHandlerSignal();
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Outbox:Enabled", "true");
            builder.UseSetting("Outbox:PollingIntervalInMilliseconds", "100");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(running);
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, WaitingHandler>();
            });
        });
        OutboxProcessor processor = app.Services.GetServices<IHostedService>().OfType<OutboxProcessor>().Single();
        Guid userId = (await RegisterAsync(app.CreateClient(), MarkedEmail(WaitingHandler.Marker))).Data;
        await running.Started.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        // Act: what the host does when it stops
        await processor.StopAsync(TestContext.Current.CancellationToken);

        // Assert
        processor.ExecuteTask.ShouldNotBeNull().IsCompletedSuccessfully.ShouldBeTrue();

        OutboxMessage message = await GetRegistrationMessageAsync(app.Services, userId);
        message.ProcessedOnUtc.ShouldBeNull();
        message.Attempts.ShouldBe(0);
        (await ConsumersOfAsync(message.Id)).ShouldBe([WelcomeEmailHandler]);
    }

    /// <summary>Stands for the host's stopping token.</summary>
    private sealed class SimulatedShutdown : IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public Guid StopWhileHandling { get; set; }

        public CancellationToken StoppingToken => _stopping.Token;

        public Task StopAsync() => _stopping.CancelAsync();

        public void Dispose() => _stopping.Dispose();
    }

    // Registered after the application's handlers, so the welcome e-mail handler has completed when this one runs.
    private sealed class StoppingHandler(SimulatedShutdown shutdown) : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public async Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            if (domainEvent.UserId != shutdown.StopWhileHandling || shutdown.StoppingToken.IsCancellationRequested)
            {
                return;
            }

            await shutdown.StopAsync();

            // A handler that honors its token gives up at once.
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class RunningHandlerSignal
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public void SignalStarted() => _started.TrySetResult();
    }

    private sealed class WaitingHandler(IUsersRepository users, RunningHandlerSignal running)
        : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public const string Marker = "waiting-";

        public async Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            if (await IsMarkedAsync(users, domainEvent.UserId, Marker, cancellationToken))
            {
                running.SignalStarted();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }
    }
}
