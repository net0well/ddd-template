using SharedKernel.Events;

namespace Domain.Users;

[DomainEventName("users.role-assigned")]
public sealed record UserRoleAssignedDomainEvent(Guid UserId, string Role) : IDomainEvent;
