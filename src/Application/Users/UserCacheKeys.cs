namespace Application.Users;

public static class UserCacheKeys
{
    /// <summary>
    /// Permissions of a user. Invalidated by <c>UserRoleAssignedDomainEventHandler</c> when a role is assigned; a new
    /// way of changing roles must raise an event too.
    /// </summary>
    public static string Permissions(Guid userId) => $"users-{userId}-permissions";
}
