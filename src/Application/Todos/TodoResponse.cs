using Domain.Todos;

namespace Application.Todos;

/// <summary>A to-do item as the API returns it, in a page of results or on its own.</summary>
public sealed class TodoResponse
{
    public Guid Id { get; init; }

    public Guid UserId { get; init; }

    public required string Description { get; init; }

    public DateTime? DueDate { get; init; }

    public IReadOnlyList<string> Labels { get; init; } = [];

    public Priority Priority { get; init; }

    public bool IsCompleted { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime? CompletedAt { get; init; }
}
