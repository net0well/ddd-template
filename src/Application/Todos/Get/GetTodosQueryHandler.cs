using Application.Abstractions.Authentication;
using Application.Abstractions.Messaging;
using Domain.Todos;
using SharedKernel.Pagination;
using SharedKernel.Results;

namespace Application.Todos.Get;

internal sealed class GetTodosQueryHandler(ITodoItemsRepository todoItems, IUserContext userContext)
    : IQueryHandler<GetTodosQuery, PagedList<TodoResponse>>
{
    public async Task<CommandResult<PagedList<TodoResponse>>> Handle(
        GetTodosQuery query,
        CancellationToken cancellationToken)
    {
        TodoItemSortField sortBy = Enum.TryParse(query.SortColumn, ignoreCase: true, out TodoItemSortField field)
            ? field
            : TodoItemSortField.CreatedAt;

        var criteria = new TodoItemSearchCriteria(
            userContext.UserId,
            query.Search,
            sortBy,
            IsDescending(query.SortOrder, sortBy),
            query.Page,
            query.PageSize);

        PagedList<TodoItem> page = await todoItems.SearchAsync(criteria, cancellationToken);

        return CommandResult.Ok(page.Map(TodoItemMappings.ToResponse));
    }

    // Without an order: newest first by creation date (the endpoint's default); the other fields ascending.
    private static bool IsDescending(string? sortOrder, TodoItemSortField sortBy) =>
        string.IsNullOrWhiteSpace(sortOrder)
            ? sortBy == TodoItemSortField.CreatedAt
            : string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase);
}
