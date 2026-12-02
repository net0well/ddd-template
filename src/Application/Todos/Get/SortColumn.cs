using System.Collections.Frozen;
using Domain.Todos;

namespace Application.Todos.Get;

/// <summary>
/// The values <c>sortColumn</c> accepts: the names of the <see cref="TodoItemSortField"/> members, in any case.
/// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> would also take a number (<c>7</c>) or a list of
/// names (<c>description,dueDate</c>, which is <see cref="TodoItemSortField.Priority"/>) and sort by something else.
/// </summary>
internal static class SortColumn
{
    private static readonly FrozenDictionary<string, TodoItemSortField> FieldsByName = Enum.GetValues<TodoItemSortField>()
        .ToFrozenDictionary(field => field.ToString(), StringComparer.OrdinalIgnoreCase);

    public static bool TryParse(string? value, out TodoItemSortField field) =>
        FieldsByName.TryGetValue(value ?? string.Empty, out field);
}
