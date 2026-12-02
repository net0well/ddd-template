using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Todos;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Results;

namespace Application.Todos.Delete;

internal sealed class DeleteTodoCommandHandler(
    ITodoItemsRepository todoItems,
    IUnitOfWork unitOfWork,
    IUserContext userContext,
    HybridCache cache)
    : ICommandHandler<DeleteTodoCommand>
{
    public async Task<CommandResult> Handle(DeleteTodoCommand command, CancellationToken cancellationToken)
    {
        TodoItem? todoItem = await todoItems.GetByIdAsync(command.TodoItemId, userContext.UserId, cancellationToken);

        if (todoItem is null)
        {
            return CommandResult.Fail(TodoItemErrors.NotFound(command.TodoItemId));
        }

        todoItem.Delete();
        todoItems.Remove(todoItem);

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Not the request's token: the deletion is committed, and a caller that gave up meanwhile must not leave the
        // deleted item to be served, on every instance, until its copy expires.
        await cache.RemoveAsync(TodoCacheKeys.ById(todoItem.UserId, todoItem.Id), CancellationToken.None);

        return CommandResult.Ok();
    }
}
