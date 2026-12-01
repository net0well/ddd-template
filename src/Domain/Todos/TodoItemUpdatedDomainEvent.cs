using SharedKernel.Events;

namespace Domain.Todos;

[DomainEventName("todos.item-updated")]
public sealed record TodoItemUpdatedDomainEvent(Guid TodoItemId) : IDomainEvent;
