using Infrastructure.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Authorization;

internal sealed class PermissionAuthorizationHandler(IServiceScopeFactory serviceScopeFactory)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        // Not succeeding is enough: anonymous users get 401, authenticated ones without the permission 403.
        if (!context.User.TryGetUserId(out Guid userId))
        {
            return;
        }

        IReadOnlyCollection<string> permissions = context.Resource is HttpContext httpContext
            // Endpoint routing passes the request: reuse its scope instead of opening one (and a DbContext) more.
            ? await httpContext.RequestServices.GetRequiredService<PermissionProvider>()
                .GetForUserIdAsync(userId, httpContext.RequestAborted)
            : await GetOutsideOfARequestAsync(userId);

        if (permissions.Contains(requirement.Permission))
        {
            context.Succeed(requirement);
        }
    }

    private async Task<IReadOnlyCollection<string>> GetOutsideOfARequestAsync(Guid userId)
    {
        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<PermissionProvider>().GetForUserIdAsync(userId);
    }
}
