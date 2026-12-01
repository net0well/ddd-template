using Domain.Todos;

namespace Application.Todos;

internal static class TodoItemMappings
{
    public static TodoResponse ToResponse(this TodoItem todoItem) => new()
    {
        Id = todoItem.Id,
        UserId = todoItem.UserId,
        Description = todoItem.Description,
        DueDate = todoItem.DueDate,
        Labels = [.. todoItem.Labels],
        Priority = todoItem.Priority,
        IsCompleted = todoItem.IsCompleted,
        CreatedAt = todoItem.CreatedOnUtc,
        CompletedAt = todoItem.CompletedAt
    };
}
