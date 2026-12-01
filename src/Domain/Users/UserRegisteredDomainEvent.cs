using SharedKernel.Events;

namespace Domain.Users;

[DomainEventName("users.registered")]
public sealed record UserRegisteredDomainEvent(Guid UserId, string Email) : IDomainEvent;
