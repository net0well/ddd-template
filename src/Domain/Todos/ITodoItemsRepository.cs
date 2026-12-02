using SharedKernel.Pagination;

namespace Domain.Todos;

/// <summary>
/// Repository of the <see cref="TodoItem"/> aggregate. Never saves: the unit of work commits what changed.
/// </summary>
public interface ITodoItemsRepository
{
    /// <summary>
    /// Loads the item, only if it belongs to <paramref name="userId"/>. What its methods change is saved by the unit
    /// of work.
    /// </summary>
    Task<TodoItem?> GetByIdAsync(Guid todoItemId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the user's items, for reading: changes made to them are not saved. To change an item, load it with
    /// <see cref="GetByIdAsync"/>.
    /// </summary>
    Task<PagedList<TodoItem>> SearchAsync(TodoItemSearchCriteria criteria, CancellationToken cancellationToken = default);

    void Add(TodoItem todoItem);

    void Remove(TodoItem todoItem);
}
