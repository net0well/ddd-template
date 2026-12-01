using SharedKernel.Events;

namespace Domain.Todos;

[DomainEventName("todos.item-completed")]
public sealed record TodoItemCompletedDomainEvent(Guid TodoItemId) : IDomainEvent;
