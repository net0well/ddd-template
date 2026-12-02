using Application.Todos;
using Application.Todos.Delete;
using Application.Todos.Update;
using Application.UnitTests.Abstractions;
using Domain.Todos;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Results;

namespace Application.UnitTests.Todos;

public sealed class UpdateAndDeleteTodoCommandHandlerTests : BaseHandlerTest
{
    private readonly ITodoItemsRepository _todoItems = Substitute.For<ITodoItemsRepository>();

    [Fact]
    public async Task Update_Should_ReturnNotFound_WhenTodoDoesNotExist()
    {
        // Arrange
        var handler = new UpdateTodoCommandHandler(_todoItems, UnitOfWork, UserContext, CreateCache());
        var command = new UpdateTodoCommand(Guid.CreateVersion7(), "New");

        // Act
        CommandResult result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.Notifications.ShouldHaveSingleItem().ShouldBe(TodoItemErrors.NotFound(command.TodoItemId));
    }

    [Fact]
    public async Task Update_Should_ChangeTheDescriptionAndSave_WhenValid()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        var handler = new UpdateTodoCommandHandler(_todoItems, UnitOfWork, UserContext, CreateCache());

        // Act
        CommandResult result = await handler.Handle(new UpdateTodoCommand(todoItem.Id, "Updated"), CancellationToken.None);

        // Assert
        result.Success.ShouldBeTrue();
        todoItem.Description.ShouldBe("Updated");
        await UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_Should_RaiseEventRemoveAndSave_WhenTodoExists()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        var handler = new DeleteTodoCommandHandler(_todoItems, UnitOfWork, UserContext, CreateCache());

        // Act
        CommandResult result = await handler.Handle(new DeleteTodoCommand(todoItem.Id), CancellationToken.None);

        // Assert
        result.Success.ShouldBeTrue();
        todoItem.DomainEvents.ShouldContain(new TodoItemDeletedDomainEvent(todoItem.Id));
        _todoItems.Received(1).Remove(todoItem);
        await UnitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Update_Should_InvalidateTheCache_WhenTheCallerGivesUpAfterTheCommit()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        HybridCache cache = Substitute.For<HybridCache>();
        var handler = new UpdateTodoCommandHandler(_todoItems, UnitOfWork, UserContext, cache);
        using var request = new CancellationTokenSource();
        CancelOnCommit(request);

        // Act
        await handler.Handle(new UpdateTodoCommand(todoItem.Id, "Updated"), request.Token);

        // Assert: the change is committed, so its stale copy must go even though the caller is gone
        await cache.Received(1).RemoveAsync(
            TodoCacheKeys.ById(CurrentUserId, todoItem.Id),
            Arg.Is<CancellationToken>(token => !token.IsCancellationRequested));
    }

    [Fact]
    public async Task Delete_Should_InvalidateTheCache_WhenTheCallerGivesUpAfterTheCommit()
    {
        // Arrange
        TodoItem todoItem = ExistingTodo();
        HybridCache cache = Substitute.For<HybridCache>();
        var handler = new DeleteTodoCommandHandler(_todoItems, UnitOfWork, UserContext, cache);
        using var request = new CancellationTokenSource();
        CancelOnCommit(request);

        // Act
        await handler.Handle(new DeleteTodoCommand(todoItem.Id), request.Token);

        // Assert: the item is deleted, so its cached copy must go even though the caller is gone
        await cache.Received(1).RemoveAsync(
            TodoCacheKeys.ById(CurrentUserId, todoItem.Id),
            Arg.Is<CancellationToken>(token => !token.IsCancellationRequested));
    }

    // The client disconnects (or times out) just as the change is committed.
    private void CancelOnCommit(CancellationTokenSource request) =>
        UnitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await request.CancelAsync();
            return 1;
        });

    private TodoItem ExistingTodo()
    {
        var todoItem = TodoItem.Create(CurrentUserId, "Original", Priority.Normal, null, []);

        _todoItems.GetByIdAsync(todoItem.Id, CurrentUserId, Arg.Any<CancellationToken>()).Returns(todoItem);

        return todoItem;
    }
}
