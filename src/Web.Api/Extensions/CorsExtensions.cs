using Microsoft.Net.Http.Headers;
using Web.Api.Idempotency;
using Web.Api.Middleware;

namespace Web.Api.Extensions;

internal static class CorsExtensions
{
    // A browser app on another origin reads only the CORS-safelisted response headers unless more are exposed.
    private static readonly string[] ExposedHeaders =
    [
        HeaderNames.Location,
        HeaderNames.RetryAfter,
        IdempotentEndpointMetadata.ReplayedHeaderName,
        RequestContextLoggingMiddleware.CorrelationIdHeaderName
    ];

    internal static IServiceCollection AddCorsInternal(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCors(options => options.AddDefaultPolicy(policy =>
            policy
                .WithOrigins(configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials()
                .WithExposedHeaders(ExposedHeaders)));

        return services;
    }
}
