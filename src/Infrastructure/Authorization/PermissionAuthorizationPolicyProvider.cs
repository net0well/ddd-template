using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Infrastructure.Authorization;

/// <summary>
/// Builds a policy for each permission name used with <c>HasPermission(...)</c>; any other name goes to the default
/// provider. Registered as a singleton: the framework uses a single instance.
/// </summary>
/// <remarks>
/// The permission policies are kept here, not added to <see cref="AuthorizationOptions"/>: the options are a plain
/// dictionary shared by every request, and writing to it while other requests read it is not thread-safe.
/// </remarks>
internal sealed class PermissionAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    private readonly ConcurrentDictionary<string, AuthorizationPolicy> _permissionPolicies = new(StringComparer.Ordinal);

    // A permission policy depends only on its name, so the framework may cache the policies per endpoint.
    public override bool AllowsCachingPolicies => true;

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) =>
        await base.GetPolicyAsync(policyName) ?? _permissionPolicies.GetOrAdd(policyName, CreatePermissionPolicy);

    private static AuthorizationPolicy CreatePermissionPolicy(string permission) =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(permission))
            .Build();
}
