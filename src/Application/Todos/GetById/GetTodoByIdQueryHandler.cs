using Application.Abstractions.Authentication;
using Application.Abstractions.Messaging;
using Domain.Todos;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Results;

namespace Application.Todos.GetById;

internal sealed class GetTodoByIdQueryHandler(
    ITodoItemsSearchableRepository todoItems,
    IUserContext userContext,
    HybridCache cache)
    : IQueryHandler<GetTodoByIdQuery, TodoResponse>
{
    public async Task<CommandResult<TodoResponse>> Handle(GetTodoByIdQuery query, CancellationToken cancellationToken)
    {
        Guid userId = userContext.UserId;

        // The state and a static factory: no closure is allocated on a cache hit, the common case.
        TodoResponse? todo = await cache.GetOrCreateAsync(
            TodoCacheKeys.ById(userId, query.TodoItemId),
            (todoItems, userId, query.TodoItemId),
            static async (state, cancellation) =>
            {
                TodoItem? todoItem = await state.todoItems.GetByIdAsync(state.TodoItemId, state.userId, cancellation);

                return todoItem?.ToResponse();
            },
            cancellationToken: cancellationToken);

        return todo is null
            ? CommandResult.Fail<TodoResponse>(TodoItemErrors.NotFound(query.TodoItemId))
            : CommandResult.Ok(todo);
    }
}
