using SharedKernel.Events;

namespace Domain.Todos;

[DomainEventName("todos.item-created")]
public sealed record TodoItemCreatedDomainEvent(Guid TodoItemId) : IDomainEvent;
