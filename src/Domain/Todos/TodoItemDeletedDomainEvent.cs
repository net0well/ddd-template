using SharedKernel.Events;

namespace Domain.Todos;

[DomainEventName("todos.item-deleted")]
public sealed record TodoItemDeletedDomainEvent(Guid TodoItemId) : IDomainEvent;
