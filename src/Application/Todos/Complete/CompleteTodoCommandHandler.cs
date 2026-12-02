using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Todos;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Results;

namespace Application.Todos.Complete;

internal sealed class CompleteTodoCommandHandler(
    ITodoItemsRepository todoItems,
    IUnitOfWork unitOfWork,
    IUserContext userContext,
    TimeProvider timeProvider,
    HybridCache cache)
    : ICommandHandler<CompleteTodoCommand>
{
    public async Task<CommandResult> Handle(CompleteTodoCommand command, CancellationToken cancellationToken)
    {
        TodoItem? todoItem = await todoItems.GetByIdAsync(command.TodoItemId, userContext.UserId, cancellationToken);

        if (todoItem is null)
        {
            return CommandResult.Fail(TodoItemErrors.NotFound(command.TodoItemId));
        }

        todoItem.Complete(timeProvider.GetUtcNow().UtcDateTime);

        if (!todoItem.IsValid)
        {
            return CommandResult.Fail(todoItem);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Not the request's token: the change is committed, and a caller that gave up meanwhile must not leave the
        // stale copy to be served, on every instance, until it expires.
        await cache.RemoveAsync(TodoCacheKeys.ById(todoItem.UserId, todoItem.Id), CancellationToken.None);

        return CommandResult.Ok();
    }
}
