using Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IntegrationTests.Authorization;

/// <summary>
/// Authorization is declared per endpoint and there is no fallback policy, so an endpoint that declares nothing is
/// open to anyone. Every endpoint must say it: <c>RequireAuthorization</c>/<c>HasPermission</c>, or
/// <c>AllowAnonymous</c> on purpose.
/// </summary>
public sealed class EndpointAuthorizationTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    [Fact]
    public void EveryEndpoint_Should_RequireAuthorizationOrAllowAnonymousExplicitly()
    {
        // Arrange
        string dashboardPath = Factory.Services.GetRequiredService<IOptions<JobsOptions>>().Value.Dashboard.Path;
        IReadOnlyList<Endpoint> endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        // Act
        string[] undeclared = [.. endpoints
            .Where(endpoint => !IsJobsDashboard(endpoint, dashboardPath))
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAuthorizeData>() is null &&
                               endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Select(endpoint => (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? endpoint.DisplayName ?? "(unnamed)")];

        // Assert
        endpoints.ShouldNotBeEmpty();
        undeclared.ShouldBeEmpty();
    }

    // The Hangfire dashboard checks its own Basic-auth credentials (Jobs.Dashboard.BasicAuthDashboardAuthorizationFilter),
    // outside ASP.NET Core authorization, and its endpoint is mapped by Hangfire. JobsTests cover it.
    private static bool IsJobsDashboard(Endpoint endpoint, string dashboardPath) =>
        endpoint is RouteEndpoint { RoutePattern.RawText: { } pattern } &&
        pattern.TrimStart('/').StartsWith($"{dashboardPath.Trim('/')}/", StringComparison.OrdinalIgnoreCase);
}
