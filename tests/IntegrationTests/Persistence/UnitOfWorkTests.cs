using Application.Abstractions.Data;
using Application.Users.SendWelcomeEmail;
using Domain.Todos;
using Domain.Users;
using Hangfire;
using Jobs;
using Jobs.Commands;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel.Notifications;
using SharedKernel.Results;

namespace IntegrationTests.Persistence;

public sealed class UnitOfWorkTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task ExecuteInTransaction_Should_RollBackTheChangesAndTheirEvents_WhenTheResultFails()
    {
        // Arrange
        string email = UniqueEmail();

        // Act
        (CommandResult result, Guid userId) = await RegisterInTransactionAsync(email, fail: true);
        await ProcessOutboxAsync();

        // Assert
        result.Success.ShouldBeFalse();
        (await UserExistsAsync(email)).ShouldBeFalse();
        WelcomeEmailWasEnqueued(userId).ShouldBeFalse();
    }

    [Fact]
    public async Task ExecuteInTransaction_Should_CommitTheChangesAndTheirEvents_WhenTheResultSucceeds()
    {
        // Arrange
        string email = UniqueEmail();

        // Act
        (CommandResult result, Guid userId) = await RegisterInTransactionAsync(email, fail: false);
        await ProcessOutboxAsync();

        // Assert
        result.Success.ShouldBeTrue();
        (await UserExistsAsync(email)).ShouldBeTrue();
        WelcomeEmailWasEnqueued(userId).ShouldBeTrue();
    }

    [Fact]
    public async Task SaveChanges_Should_RefuseToPersistAnInvalidAggregate()
    {
        // Arrange
        using IServiceScope scope = Factory.Services.CreateScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var invalid = TodoItem.Create(Guid.CreateVersion7(), string.Empty, Priority.Low, null, []);
        scope.ServiceProvider.GetRequiredService<ITodoItemsRepository>().Add(invalid);

        // Act & Assert
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(
            () => unitOfWork.SaveChangesAsync());
        exception.Message.ShouldContain("TodoItems.DescriptionRequired");
    }

    [Fact]
    public async Task SaveChanges_Should_Refuse_WhenATrackedAggregateRejectedAChange()
    {
        // Arrange: a handler forgot to check IsValid; the rejected change left the item untouched but notified
        (Guid userId, Guid todoId) = await CreatePersistedTodoAsync();
        using IServiceScope scope = Factory.Services.CreateScope();
        TodoItem todoItem = await LoadTrackedAsync(scope, todoId, userId);
        todoItem.UpdateDescription(string.Empty);

        // Act & Assert: a loud failure instead of a silent success that saved nothing
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
        exception.Message.ShouldContain("TodoItems.DescriptionRequired");
    }

    [Fact]
    public async Task SaveChanges_Should_RejectAWriteBasedOnAStaleRead()
    {
        // Arrange: two requests load the same item before either saves
        (Guid userId, Guid todoId) = await CreatePersistedTodoAsync();
        using IServiceScope first = Factory.Services.CreateScope();
        using IServiceScope second = Factory.Services.CreateScope();
        (await LoadTrackedAsync(first, todoId, userId)).UpdateDescription("First writer");
        (await LoadTrackedAsync(second, todoId, userId)).UpdateDescription("Second writer");

        // Act
        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

        // Assert
        await Should.ThrowAsync<DataConflictException>(
            () => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
    }

    private static async Task<TodoItem> LoadTrackedAsync(IServiceScope scope, Guid todoId, Guid userId) =>
        (await scope.ServiceProvider.GetRequiredService<ITodoItemsRepository>().GetByIdAsync(todoId, userId))
        .ShouldNotBeNull();

    private async Task<(Guid UserId, Guid TodoId)> CreatePersistedTodoAsync()
    {
        Guid userId = await RegisterUserAsync(UniqueEmail());

        using IServiceScope scope = Factory.Services.CreateScope();
        var todoItem = TodoItem.Create(userId, "Concurrency", Priority.Low, null, []);
        scope.ServiceProvider.GetRequiredService<ITodoItemsRepository>().Add(todoItem);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return (userId, todoItem.Id);
    }

    private async Task<(CommandResult Result, Guid UserId)> RegisterInTransactionAsync(string email, bool fail)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        IUsersRepository users = scope.ServiceProvider.GetRequiredService<IUsersRepository>();
        var user = User.Create(Email.Create(email), "Unit", "OfWork", "hash");

        CommandResult result = await unitOfWork.ExecuteInTransactionAsync(async cancellationToken =>
        {
            users.Add(user);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            return fail
                ? CommandResult.Fail(Notification.BusinessRule("Test.ForcedFailure", "Rolls the transaction back."))
                : CommandResult.Ok();
        });

        return (result, user.Id);
    }

    private async Task<bool> UserExistsAsync(string email)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IUsersRepository>()
            .ExistsByEmailAsync(Email.Create(email));
    }

    private bool WelcomeEmailWasEnqueued(Guid userId) =>
        Factory.Services.GetRequiredService<JobStorage>().GetMonitoringApi()
            .EnqueuedJobs(Queues.Default, 0, 1000)
            .Any(job =>
                job.Value.Job?.Type == typeof(CommandJob<SendWelcomeEmailCommand>) &&
                ((SendWelcomeEmailCommand)job.Value.Job.Args[0]).UserId == userId);
}
