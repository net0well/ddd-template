using System.Collections.Concurrent;
using System.Globalization;
using Domain.Users;
using Infrastructure.Database;
using Infrastructure.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SharedKernel.Events;

namespace IntegrationTests.Outbox;

public sealed class OutboxTests(IntegrationTestWebAppFactory factory) : OutboxTestBase(factory)
{
    [Fact]
    public async Task DomainEvent_Should_BeSavedWithTheChange_AndDeliveredLater_InTheRequestTrace()
    {
        // Arrange
        string email = UniqueEmail();

        // Act
        Envelope<Guid> registration = await RegisterAsync(HttpClient, email);
        Guid userId = registration.Data;

        OutboxMessage pending = await GetRegistrationMessageAsync(Factory.Services, userId);
        int enqueuedBeforeDelivery = WelcomeEmailsEnqueued(userId);

        await ProcessOutboxAsync();

        OutboxMessage delivered = await GetRegistrationMessageAsync(Factory.Services, userId);

        // Assert
        pending.ProcessedOnUtc.ShouldBeNull();
        pending.TraceParent.ShouldNotBeNull().ShouldContain(registration.TraceId!);
        enqueuedBeforeDelivery.ShouldBe(0);

        delivered.ProcessedOnUtc.ShouldNotBeNull();
        delivered.Attempts.ShouldBe(0);
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    [Fact]
    public async Task WelcomeEmailJob_Should_KeepTheEmailOutOfItsStoredArguments()
    {
        // Arrange
        string email = UniqueEmail();
        Guid userId = (await RegisterAsync(HttpClient, email)).Data;

        // Act
        await ProcessOutboxAsync();

        // Assert: Hangfire shows the arguments of a job on its dashboard and keeps those of failed jobs
        string stored = await StoredJobAsync(WelcomeEmailJobs(userId).ShouldHaveSingleItem());
        stored.ShouldContain(userId.ToString());
        stored.ShouldNotContain(email, Case.Insensitive);
    }

    [Fact]
    public async Task FailingHandler_Should_BeRetried_WithoutRepeatingTheHandlersThatSucceeded()
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, FailingHandler>()));
        Guid userId = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;

        // Act: first attempt, then the retry once the backoff is over
        await ProcessOutboxAsync(app.Services);
        OutboxMessage afterFirstAttempt = await GetRegistrationMessageAsync(app.Services, userId);

        await MakeDueAsync(afterFirstAttempt.Id);
        await ProcessOutboxAsync(app.Services);
        OutboxMessage afterRetry = await GetRegistrationMessageAsync(app.Services, userId);

        // Assert
        afterFirstAttempt.Attempts.ShouldBe(1);
        afterFirstAttempt.NextAttemptOnUtc.ShouldNotBeNull();

        afterRetry.ProcessedOnUtc.ShouldBeNull();
        afterRetry.Attempts.ShouldBe(2);
        afterRetry.Error.ShouldNotBeNull().ShouldContain("Simulated handler failure");

        (await ConsumersOfAsync(afterRetry.Id)).ShouldBe([WelcomeEmailHandler]);
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    [Fact]
    public async Task FailingHandler_Should_StillBeRetried_AfterFiveFailedAttempts()
    {
        // Arrange: a downstream service down for half a minute must not turn the messages into dead letters
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, FailingHandler>()));
        Guid userId = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;

        // Act: five attempts (2 + 4 + 8 + 16 s of backoff in between), each as soon as it is due
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await ProcessOutboxAsync(app.Services);
            await MakeDueAsync((await GetRegistrationMessageAsync(app.Services, userId)).Id);
        }

        // Assert
        OutboxMessage message = await GetRegistrationMessageAsync(app.Services, userId);
        message.Attempts.ShouldBe(5);
        message.DeadLetteredOnUtc.ShouldBeNull();
        message.NextAttemptOnUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task FailingHandler_Should_BecomeADeadLetter_AfterTheMaximumAttempts()
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, FailingHandler>()));
        int maxAttempts = app.Services.GetRequiredService<IOptions<OutboxOptions>>().Value.MaxAttempts;
        Guid userId = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;

        // Act: one more delivery attempt than allowed
        for (int attempt = 0; attempt <= maxAttempts; attempt++)
        {
            await ProcessOutboxAsync(app.Services);
            await MakeDueAsync((await GetRegistrationMessageAsync(app.Services, userId)).Id);
        }

        // Assert
        OutboxMessage message = await GetRegistrationMessageAsync(app.Services, userId);
        message.Attempts.ShouldBe(maxAttempts);
        message.DeadLetteredOnUtc.ShouldNotBeNull();
        message.ProcessedOnUtc.ShouldBeNull();
    }

    [Fact]
    public async Task ConcurrentProcessors_Should_NeverDeliverTheSameMessageTwice()
    {
        // Arrange: small batches so both processors keep claiming while the other one holds rows
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Outbox:BatchSize", "3"));
        var userIds = new List<Guid>();

        for (int user = 0; user < 12; user++)
        {
            userIds.Add((await RegisterAsync(HttpClient, UniqueEmail())).Data);
        }

        // Act
        await Task.WhenAll(ProcessOutboxAsync(app.Services), ProcessOutboxAsync(app.Services), ProcessOutboxAsync());

        // Assert
        userIds.ShouldAllBe(userId => WelcomeEmailsEnqueued(userId) == 1);
    }

    [Fact]
    public async Task TimedOutHandler_Should_CountAsAFailedAttempt_WithoutAbortingTheOtherHandlers()
    {
        // Arrange: an HttpClient timeout surfaces as a TaskCanceledException, not as a regular exception
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, TimingOutHandler>()));
        Guid userId = (await RegisterAsync(app.CreateClient(), MarkedEmail(TimingOutHandler.Marker))).Data;

        // Act
        await ProcessOutboxAsync(app.Services);

        // Assert
        OutboxMessage message = await GetRegistrationMessageAsync(app.Services, userId);
        message.Attempts.ShouldBeGreaterThanOrEqualTo(1);
        message.ProcessedOnUtc.ShouldBeNull();
        message.Error.ShouldNotBeNull().ShouldContain(nameof(TimingOutHandler));

        (await ConsumersOfAsync(message.Id)).ShouldBe([WelcomeEmailHandler]);
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    [Fact]
    public async Task StuckHandler_Should_BeCancelledAfterTheHandlerTimeout()
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Outbox:HandlerTimeoutInSeconds", "1");
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, StuckHandler>());
        });
        Guid userId = (await RegisterAsync(app.CreateClient(), MarkedEmail(StuckHandler.Marker))).Data;

        // Act
        await ProcessOutboxAsync(app.Services);

        // Assert
        OutboxMessage message = await GetRegistrationMessageAsync(app.Services, userId);
        message.Attempts.ShouldBeGreaterThanOrEqualTo(1);
        message.Error.ShouldNotBeNull().ShouldContain("did not finish within 1 s");
    }

    [Fact]
    public async Task Processor_Should_KeepTheApplicationRunning_WhenAHandlerTimesOut()
    {
        // Arrange: the background processor itself, not the test helper
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Outbox:Enabled", "true");
            builder.UseSetting("Outbox:PollingIntervalInMilliseconds", "100");
            builder.ConfigureTestServices(services =>
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, TimingOutHandler>());
        });
        IHostApplicationLifetime lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        Guid userId = (await RegisterAsync(app.CreateClient(), MarkedEmail(TimingOutHandler.Marker))).Data;

        // Act
        OutboxMessage message = await WaitForFirstAttemptAsync(app.Services, userId);

        // Assert: the failure was recorded and the host was not stopped by an exception escaping the processor
        message.Error.ShouldNotBeNull().ShouldContain(nameof(TimingOutHandler));
        lifetime.ApplicationStopping.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task Handlers_Should_EachRunInTheirOwnScope()
    {
        // Arrange
        var recorder = new ScopeRecorder();
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(recorder);
                services.AddScoped<ScopeProbe>();
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, FirstRecordingHandler>();
                services.AddScoped<IDomainEventHandler<UserRegisteredDomainEvent>, SecondRecordingHandler>();
            }));
        Guid userId = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;

        // Act
        await ProcessOutboxAsync(app.Services);

        // Assert: a handler's scoped services (its DbContext above all) are never shared with another handler
        Guid[] scopes = [.. recorder.Scopes.Where(entry => entry.UserId == userId).Select(entry => entry.ScopeId)];
        scopes.Length.ShouldBe(2);
        scopes.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task Cleanup_Should_DeleteOnlyMessagesProcessedBeforeTheRetention()
    {
        // Arrange
        OutboxMessage old = Processed(DateTime.UtcNow.AddDays(-30));
        OutboxMessage recent = Processed(DateTime.UtcNow.AddMinutes(-1));
        await AddAsync(old, recent);

        // Act
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<OutboxBatchProcessor>().DeleteProcessedAsync(CancellationToken.None);

        // Assert
        (await ExistsAsync(old.Id)).ShouldBeFalse();
        (await ExistsAsync(recent.Id)).ShouldBeTrue();
    }

    private static OutboxMessage Processed(DateTime processedOnUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        Type = typeof(UserRegisteredDomainEvent).FullName!,
        Content = "{}",
        OccurredOnUtc = processedOnUtc,
        ProcessedOnUtc = processedOnUtc
    };

    private static async Task<OutboxMessage> WaitForFirstAttemptAsync(IServiceProvider services, Guid userId)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);

        while (true)
        {
            OutboxMessage message = await GetRegistrationMessageAsync(services, userId);

            if (message.Attempts > 0 || DateTime.UtcNow > deadline)
            {
                return message;
            }

            await Task.Delay(100);
        }
    }

    private async Task<bool> ExistsAsync(Guid id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .OutboxMessages.AnyAsync(message => message.Id == id);
    }

    // The job as Hangfire stored it (its invocation data and arguments): what its dashboard shows.
    private async Task<string> StoredJobAsync(string jobId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database
            .SqlQuery<string>($"""
                SELECT invocationdata::text || arguments::text AS "Value"
                FROM hangfire.job
                WHERE id = {long.Parse(jobId, CultureInfo.InvariantCulture)}
                """)
            .SingleAsync();
    }

    private sealed class FailingHandler : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated handler failure.");
    }

    private sealed class TimingOutHandler(IUsersRepository users) : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public const string Marker = "timeout-";

        public async Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            if (await IsMarkedAsync(users, domainEvent.UserId, Marker, cancellationToken))
            {
                throw new TaskCanceledException("Simulated HttpClient timeout.");
            }
        }
    }

    private sealed class StuckHandler(IUsersRepository users) : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public const string Marker = "stuck-";

        public async Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            if (await IsMarkedAsync(users, domainEvent.UserId, Marker, cancellationToken))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }
    }

    private sealed class ScopeProbe
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class ScopeRecorder
    {
        public ConcurrentBag<(Guid UserId, Guid ScopeId)> Scopes { get; } = [];
    }

    private sealed class FirstRecordingHandler(ScopeProbe probe, ScopeRecorder recorder)
        : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            recorder.Scopes.Add((domainEvent.UserId, probe.Id));
            return Task.CompletedTask;
        }
    }

    private sealed class SecondRecordingHandler(ScopeProbe probe, ScopeRecorder recorder)
        : IDomainEventHandler<UserRegisteredDomainEvent>
    {
        public Task Handle(UserRegisteredDomainEvent domainEvent, CancellationToken cancellationToken)
        {
            recorder.Scopes.Add((domainEvent.UserId, probe.Id));
            return Task.CompletedTask;
        }
    }
}
