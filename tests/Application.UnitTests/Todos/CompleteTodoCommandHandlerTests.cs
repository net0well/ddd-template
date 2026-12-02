using Application.Todos;
using Application.Todos.Complete;
using Application.UnitTests.Abstractions;
using Domain.Todos;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Results;

namespace Application.UnitTests.Todos;

public sealed class CompleteTodoCommandHandlerTests : BaseHandlerTest
{
    private readonly ITodoItemsRepository _todoItems = Substitute.For<ITodoItemsRepository>();
    private readonly HybridCache _cache = CreateCache();
    private readonly CompleteTodoCommandHandler _handler;

    public CompleteTodoCommandHandlerTests()
    {
        _handler = new CompleteTodoCommandHandler(_todoItems, UnitOfWork, UserContext, Clock, _cache);
    }

    [Fact]
    public async Task Handle_Should_ReturnNotFound_WhenTodoDoesNotExist()
    {
        // Arrange
        var command = new CompleteTodoCommand(Guid.CreateVersion7());

        // Act
        CommandResult result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(TodoItemErrors.NotFound(command.TodoItemId));
    }

    [Fact]
    public async Task Handle_Should_ReturnBusinessRule_AndNotSave_WhenAlreadyCompleted()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        todoItem.Complete(UtcNow);

        // Act
        CommandResult result = await _handler.Handle(new CompleteTodoCommand(todoItem.Id), CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(TodoItemErrors.AlreadyCompleted(todoItem.Id));
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Handle_Should_CompleteSaveAndInvalidateCache_WhenValid()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        string cacheKey = TodoCacheKeys.ById(CurrentUserId, todoItem.Id);
        await _cache.SetAsync(cacheKey, "cached", cancellationToken: TestContext.Current.CancellationToken);

        // Act
        CommandResult result = await _handler.Handle(new CompleteTodoCommand(todoItem.Id), CancellationToken.None);

        // Assert
        result.Success.ShouldBeTrue();
        todoItem.IsCompleted.ShouldBeTrue();
        todoItem.DomainEvents.ShouldContain(new TodoItemCompletedDomainEvent(todoItem.Id));
        await UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        (await _cache.GetOrCreateAsync(cacheKey, _ => ValueTask.FromResult("recomputed"), cancellationToken: TestContext.Current.CancellationToken)).ShouldBe("recomputed");
    }

    [Fact]
    public async Task Handle_Should_InvalidateTheCache_WhenTheCallerGivesUpAfterTheCommit()
    {
        // Arrange: the client disconnects (or times out) just as the change is committed
        TodoItem todoItem = ExistingTodo();
        HybridCache cache = Substitute.For<HybridCache>();
        var handler = new CompleteTodoCommandHandler(_todoItems, UnitOfWork, UserContext, Clock, cache);
        using var request = new CancellationTokenSource();
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await request.CancelAsync();
            return 1;
        });

        // Act
        await handler.Handle(new CompleteTodoCommand(todoItem.Id), request.Token);

        // Assert: the change is committed, so its stale copy must go even though the caller is gone
        await cache.Received(1).RemoveAsync(
            TodoCacheKeys.ById(CurrentUserId, todoItem.Id),
            Arg.Is<CancellationToken>(token => !token.IsCancellationRequested));
    }

    private TodoItem ExistingTodo()
    {
        var todoItem = TodoItem.Create(CurrentUserId, "Finish me", Priority.Normal, null, []);

        _todoItems.GetByIdAsync(todoItem.Id, CurrentUserId, Arg.Any<CancellationToken>()).Returns(todoItem);

        return todoItem;
    }
}
