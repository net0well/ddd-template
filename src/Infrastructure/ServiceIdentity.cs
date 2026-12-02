using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Infrastructure;

/// <summary>
/// How the service identifies itself: in its traces, metrics and logs, and as the name of its cache.
/// </summary>
public static class ServiceIdentity
{
    // The standard OpenTelemetry setting for the service name.
    private const string ServiceNameKey = "OTEL_SERVICE_NAME";

    /// <summary>
    /// <c>OTEL_SERVICE_NAME</c> when set, otherwise the application name. One name for the traces, the metrics and the
    /// logs, so a service's telemetry is not split between two names; and for the cache, so that services sharing a
    /// Redis neither read each other's entries nor evict each other's copies.
    /// </summary>
    public static string GetServiceName(this IConfiguration configuration)
    {
        string? name = configuration[ServiceNameKey];

        // The application name as the host resolves it (IHostEnvironment.ApplicationName): its setting, or else the
        // name of the entry assembly.
        if (string.IsNullOrWhiteSpace(name))
        {
            name = configuration[HostDefaults.ApplicationKey];
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = Assembly.GetEntryAssembly()?.GetName().Name;
        }

        // OpenTelemetry's name for a service that does not say.
        return string.IsNullOrWhiteSpace(name) ? "unknown_service" : name;
    }
}
