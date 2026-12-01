using Application.Users;
using Domain.Users;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using SharedKernel.DependencyInjection;

namespace Infrastructure.Authorization;

/// <summary>
/// The permissions of a user, from their roles. Cached for ten minutes and invalidated when a role is assigned
/// (see <c>UserRoleAssignedDomainEventHandler</c>).
/// </summary>
/// <remarks>
/// The invalidation runs when the outbox delivers the event, about a second after the change, and reaches every
/// instance through the Redis backplane. Without Redis it reaches only the instance that delivered the event: with
/// more than one instance, configure Redis or the others keep the old permissions until the entry expires.
/// </remarks>
internal sealed class PermissionProvider(ApplicationDbContext context, HybridCache cache) : IInjectScoped
{
    private static readonly HybridCacheEntryOptions CacheOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(10),
        LocalCacheExpiration = TimeSpan.FromMinutes(10)
    };

    /// <returns>A handful of names at most, so a plain array is the cheapest set to search.</returns>
    /// <remarks>
    /// Runs on every request to a protected endpoint: the state and a static factory mean a cache hit allocates no
    /// closure.
    /// </remarks>
    public async Task<IReadOnlyCollection<string>> GetForUserIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await cache.GetOrCreateAsync(
            UserCacheKeys.Permissions(userId),
            (context, userId),
            static async (state, cancellation) =>
            {
                IReadOnlyList<string>? roles = await state.context.Users
                    .AsNoTracking()
                    .Where(user => user.Id == state.userId)
                    .Select(user => user.Roles)
                    .SingleOrDefaultAsync(cancellation);

                return roles is null ? [] : RolePermissions.For(roles).ToArray();
            },
            CacheOptions,
            cancellationToken: cancellationToken);
}
