using System.Globalization;
using System.Threading.RateLimiting;
using Application.Abstractions.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using SharedKernel.Notifications;
using SharedKernel.Results;
using Web.Api.Http;

namespace Web.Api.Extensions;

/// <remarks>
/// The counters live in each instance's memory: with N instances behind a load balancer, a client gets up to N times
/// the configured limit. Enforce a global limit at the gateway (or with a limiter backed by a shared store).
/// </remarks>
internal static class RateLimitingExtensions
{
    internal static IServiceCollection AddRateLimitingInternal(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(configuration.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;
        });

        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<RateLimitingOptions>>((options, rateLimiting) =>
            {
                FixedWindowLimitOptions global = rateLimiting.Value.Global;
                FixedWindowLimitOptions authentication = rateLimiting.Value.Authentication;

                // Global fixed window, partitioned by authenticated user or client IP.
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(UserOrClientIpPartition(httpContext), _ => FixedWindow(global)));

                // Stricter policy for the authentication endpoints, against brute force. By client IP only: these
                // endpoints are anonymous, and a partition per user would give every valid access token sent along a
                // fresh bucket of attempts.
                options.AddPolicy(RateLimitingPolicies.Authentication, httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(ClientIpPartition(httpContext), _ => FixedWindow(authentication)));
            });

        return services;
    }

    private static string UserOrClientIpPartition(HttpContext httpContext) =>
        httpContext.RequestServices.GetRequiredService<IUserContext>().TryGetUserId(out Guid userId)
            ? $"user:{userId}"
            : ClientIpPartition(httpContext);

    private static string ClientIpPartition(HttpContext httpContext) => $"ip:{httpContext.GetClientIp() ?? "unknown"}";

    private static FixedWindowRateLimiterOptions FixedWindow(FixedWindowLimitOptions limit) => new()
    {
        PermitLimit = limit.PermitLimit,
        Window = TimeSpan.FromSeconds(limit.WindowInSeconds)
    };

    // Same envelope as every other error, plus Retry-After when the limiter knows it.
    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        await context.HttpContext.Response.WriteAsJsonAsync(
            CommandResult.Fail(Notification.BusinessRule("Request.RateLimited", "Muitas requisições. Tente novamente mais tarde.")),
            cancellationToken);
    }
}
