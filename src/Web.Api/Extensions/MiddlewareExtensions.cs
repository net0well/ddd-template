using Web.Api.Idempotency;
using Web.Api.Middleware;

namespace Web.Api.Extensions;

public static class MiddlewareExtensions
{
    public static IApplicationBuilder UseRequestContextLogging(this IApplicationBuilder app)
    {
        app.UseMiddleware<RequestContextLoggingMiddleware>();

        return app;
    }

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        app.UseMiddleware<SecurityHeadersMiddleware>();

        return app;
    }

    /// <summary>Required by <c>.WithIdempotency()</c>: lets the idempotency filter read the request body again.</summary>
    public static IApplicationBuilder UseIdempotentRequests(this IApplicationBuilder app)
    {
        app.UseMiddleware<IdempotentRequestBufferingMiddleware>();

        return app;
    }
}
