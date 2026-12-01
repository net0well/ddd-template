using Domain.Users;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.Events;

namespace Application.Users.RoleAssigned;

// Permissions are derived from roles and cached per user: drop the cached set once the new role is committed. With
// the distributed cache and its backplane, every instance drops its local copy too.
internal sealed class UserRoleAssignedDomainEventHandler(HybridCache cache)
    : IDomainEventHandler<UserRoleAssignedDomainEvent>
{
    public async Task Handle(UserRoleAssignedDomainEvent domainEvent, CancellationToken cancellationToken) =>
        await cache.RemoveAsync(UserCacheKeys.Permissions(domainEvent.UserId), cancellationToken);
}
