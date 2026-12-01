using Application.Abstractions.Data;
using Domain.Users;
using Infrastructure.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Authorization;

public sealed class PermissionCacheTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public async Task AssigningARole_Should_RefreshTheCachedPermissions()
    {
        // Arrange: the member's permissions are cached
        Guid userId = await RegisterUserAsync(UniqueEmail());
        (await GetPermissionsAsync(userId)).ShouldNotContain(Permissions.UsersManage);

        // Act
        await AssignRoleAsync(userId, Role.Admin);
        await ProcessOutboxAsync();

        // Assert: without the invalidation, the cached member permissions would be served for ten more minutes
        (await GetPermissionsAsync(userId)).ShouldContain(Permissions.UsersManage);
    }

    private async Task<IReadOnlyCollection<string>> GetPermissionsAsync(Guid userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<PermissionProvider>().GetForUserIdAsync(userId);
    }

    private async Task AssignRoleAsync(Guid userId, string role)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        User user = (await scope.ServiceProvider.GetRequiredService<IUsersWritableRepository>().GetByIdAsync(userId))
            .ShouldNotBeNull();
        user.AssignRole(role);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }
}
