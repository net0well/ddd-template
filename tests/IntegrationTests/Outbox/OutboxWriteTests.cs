using Domain.Todos;
using Domain.Users;
using Infrastructure.Database;
using Infrastructure.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Outbox;

/// <summary>What a save writes to the outbox, whichever SaveChanges overload is called.</summary>
public sealed class OutboxWriteTests(IntegrationTestWebAppFactory factory) : OutboxTestBase(factory)
{
    [Fact]
    public async Task RegisteredEvent_Should_KeepTheEmailOutOfTheOutbox()
    {
        // Arrange
        string email = UniqueEmail();

        // Act
        Guid userId = (await RegisterAsync(HttpClient, email)).Data;

        // Assert: personal data stays in the users table, where it can be corrected or erased
        OutboxMessage message = await GetRegistrationMessageAsync(Factory.Services, userId);
        message.Content.ShouldNotContain(email, Case.Insensitive);
    }

    [Fact]
    public async Task SaveChangesWithoutAcceptingChanges_Should_StillWriteTheDomainEventsToTheOutbox()
    {
        // Arrange
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = User.Create(Email.Create(UniqueEmail()), "Outbox", "Test", "hash");
        db.Users.Add(user);

        // Act
        await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, TestContext.Current.CancellationToken);

        // Assert
        (await FindRegistrationMessageAsync(Factory.Services, user.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task SaveChangesWithoutAcceptingChanges_Should_StillRefuseAnInvalidAggregate()
    {
        // Arrange: a handler forgot to check IsValid
        Guid userId = await RegisterUserAsync(UniqueEmail());
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.TodoItems.Add(TodoItem.Create(userId, string.Empty, Priority.Low, null, []));

        // Act & Assert
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(acceptAllChangesOnSuccess: false, TestContext.Current.CancellationToken));
        exception.Message.ShouldContain("TodoItems.DescriptionRequired");
    }

    [Fact]
    public void SynchronousSaveChanges_Should_AlsoWriteTheDomainEventsToTheOutbox()
    {
        // Arrange
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = User.Create(Email.Create(UniqueEmail()), "Outbox", "Test", "hash");
        db.Users.Add(user);

        // Act
        db.SaveChanges();

        // Assert
        using IServiceScope check = Factory.Services.CreateScope();
        RegistrationMessages(check.ServiceProvider.GetRequiredService<ApplicationDbContext>(), user.Id).Count().ShouldBe(1);
    }
}
