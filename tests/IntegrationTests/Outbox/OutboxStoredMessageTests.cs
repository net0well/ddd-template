using Domain.Users;
using Infrastructure.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SharedKernel.Events;

namespace IntegrationTests.Outbox;

/// <summary>
/// Messages as they are stored, which the processor cannot always deliver as is: unknown types, content that cannot
/// be read back, content written by an earlier version of an event.
/// </summary>
public sealed class OutboxStoredMessageTests(IntegrationTestWebAppFactory factory) : OutboxTestBase(factory)
{
    private const string UnknownType = "Domain.Removed.SomethingHappenedDomainEvent";

    [Fact]
    public async Task UnknownEventType_Should_BeRetriedLater_WithoutCountingAnAttempt_NorBlockingTheQueue()
    {
        // Arrange: during a rolling deploy, an instance still on the old version claims an event only the new one knows
        OutboxMessage unknown = Message(UnknownType, "{}", DateTime.UtcNow);
        await AddAsync(unknown);
        Guid userId = (await RegisterAsync(HttpClient, UniqueEmail())).Data;

        // Act
        await ProcessOutboxAsync();

        // Assert: left for an instance that knows the event
        OutboxMessage pending = await FindAsync(unknown.Id);
        pending.ProcessedOnUtc.ShouldBeNull();
        pending.DeadLetteredOnUtc.ShouldBeNull();
        pending.Attempts.ShouldBe(0);
        pending.NextAttemptOnUtc.ShouldNotBeNull().ShouldBeGreaterThan(DateTime.UtcNow);
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    [Fact]
    public async Task UnknownEventType_Should_BecomeADeadLetter_OnceOlderThanTheGracePeriod()
    {
        // Arrange
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Outbox:UnknownEventTypeGracePeriodInMinutes", "0"));
        OutboxMessage unknown = Message(UnknownType, "{}", DateTime.UtcNow);
        await AddAsync(unknown);
        Guid userId = (await RegisterAsync(HttpClient, UniqueEmail())).Data;

        // Act
        await ProcessOutboxAsync(app.Services);

        // Assert
        OutboxMessage deadLetter = await FindAsync(unknown.Id);
        deadLetter.ProcessedOnUtc.ShouldBeNull();
        deadLetter.DeadLetteredOnUtc.ShouldNotBeNull();
        deadLetter.Error.ShouldNotBeNull().ShouldContain("Unknown event type");
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    [Fact]
    public async Task ContentThatCannotBeDeserialized_Should_BecomeADeadLetter_WithoutBlockingTheQueue()
    {
        // Arrange: an event that serializes but cannot be read back (a value object in its payload), the oldest
        // pending message, so it is claimed first
        var serializer = new DomainEventSerializer([typeof(User).Assembly, typeof(UndeserializableDomainEvent).Assembly]);
        await using WebApplicationFactory<Program> app = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(serializer))));
        (string type, string content) = serializer.Serialize(new UndeserializableDomainEvent(Email.Create("broken@example.com")));
        OutboxMessage broken = Message(type, content, DateTime.UtcNow.AddMinutes(-1));
        await AddAsync(broken);
        Guid userId = (await RegisterAsync(app.CreateClient(), UniqueEmail())).Data;

        // Act
        await ProcessOutboxAsync(app.Services);

        // Assert
        OutboxMessage deadLetter = await FindAsync(broken.Id);
        deadLetter.ProcessedOnUtc.ShouldBeNull();
        deadLetter.DeadLetteredOnUtc.ShouldNotBeNull();
        deadLetter.Error.ShouldNotBeNull().ShouldContain(nameof(NotSupportedException));

        (await GetRegistrationMessageAsync(app.Services, userId)).ProcessedOnUtc.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task ContentWithoutTheEventData_Should_BecomeADeadLetter_InsteadOfBeingDeliveredWithDefaults(string content)
    {
        // Arrange: a payload that lacks what the event requires (here its userId, e.g. renamed since it was written)
        OutboxMessage message = Message("users.registered", content, DateTime.UtcNow);
        await AddAsync(message);

        // Act
        await ProcessOutboxAsync();

        // Assert: never delivered as the registration of user Guid.Empty
        OutboxMessage deadLetter = await FindAsync(message.Id);
        deadLetter.ProcessedOnUtc.ShouldBeNull();
        deadLetter.DeadLetteredOnUtc.ShouldNotBeNull();
        deadLetter.Error.ShouldNotBeNull().ShouldContain("Invalid content");
        WelcomeEmailsEnqueued(Guid.Empty).ShouldBe(0);
    }

    [Fact]
    public async Task RegisteredEvent_Should_StillBeDelivered_WhenWrittenWithTheEmail()
    {
        // Arrange: written by a version whose event still carried the e-mail
        var userId = Guid.CreateVersion7();
        OutboxMessage legacy = Message(
            "users.registered",
            $$"""{"userId":"{{userId}}","email":"legacy@example.com"}""",
            DateTime.UtcNow);
        await AddAsync(legacy);

        // Act
        await ProcessOutboxAsync();

        // Assert
        (await FindAsync(legacy.Id)).ProcessedOnUtc.ShouldNotBeNull();
        WelcomeEmailsEnqueued(userId).ShouldBe(1);
    }

    private static OutboxMessage Message(string type, string content, DateTime occurredOnUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        Type = type,
        Content = content,
        OccurredOnUtc = occurredOnUtc
    };

    // Serializes, but System.Text.Json cannot build an Email back (it has no public constructor): what the
    // architecture tests forbid in the events of the Domain.
    [DomainEventName("tests.undeserializable")]
    private sealed record UndeserializableDomainEvent(Email Email) : IDomainEvent;
}
