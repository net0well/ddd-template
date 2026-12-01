using Domain.Users;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace IntegrationTests.Authorization;

public sealed class PermissionAuthorizationPolicyProviderTests
{
    [Fact]
    public async Task Provider_Should_ServeOnePolicyPerPermission_UnderConcurrency_WithoutWritingToTheOptions()
    {
        // Arrange
        var options = new AuthorizationOptions();
        var provider = new PermissionAuthorizationPolicyProvider(Options.Create(options));

        // Act: many first requests at once, the situation that used to write to the shared options
        AuthorizationPolicy?[] policies = await Task.WhenAll(Enumerable.Range(0, 200)
            .Select(_ => Task.Run(() => provider.GetPolicyAsync(Permissions.UsersAccess), TestContext.Current.CancellationToken)));

        // Assert
        AuthorizationPolicy policy = policies[0].ShouldNotBeNull();
        policies.ShouldAllBe(other => ReferenceEquals(other, policy));
        policy.Requirements.OfType<PermissionRequirement>().ShouldHaveSingleItem().Permission.ShouldBe(Permissions.UsersAccess);
        options.GetPolicy(Permissions.UsersAccess).ShouldBeNull();
        provider.AllowsCachingPolicies.ShouldBeTrue();
    }
}
