using HealthChecks.UI.Client;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Web.Api.Extensions;

internal static class HealthCheckExtensions
{
    /// <summary>
    /// <c>/health/live</c>: the process is up (no dependency checks). <c>/health</c>: ready to serve, the checks
    /// tagged <c>ready</c> (database, outbox, Redis when configured); Degraded still answers 200, only Unhealthy
    /// takes the instance out of rotation. Details only in Development — they can expose infrastructure information.
    /// </summary>
    internal static WebApplication MapHealthCheckEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("health/live", new HealthCheckOptions { Predicate = _ => false })
            .DisableRateLimiting();

        var readinessOptions = new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(Infrastructure.DependencyInjection.HealthCheckReadyTag)
        };

        if (app.Environment.IsDevelopment())
        {
            readinessOptions.ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse;
        }

        app.MapHealthChecks("health", readinessOptions).DisableRateLimiting();

        return app;
    }
}
