using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Web.Api.Http;

/// <summary>Bound from the <c>RateLimiting</c> section and validated at startup.</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Every request, per authenticated user or client IP.</summary>
    [ValidateObjectMembers]
    public FixedWindowLimitOptions Global { get; init; } = new() { PermitLimit = 100, WindowInSeconds = 60 };

    /// <summary>Login, registration and token refresh, per client IP: against brute force.</summary>
    [ValidateObjectMembers]
    public FixedWindowLimitOptions Authentication { get; init; } = new() { PermitLimit = 10, WindowInSeconds = 60 };
}

/// <summary>
/// Up to <see cref="PermitLimit"/> requests every <see cref="WindowInSeconds"/> seconds. A limiter cannot be built
/// with 0: it would fail on every request instead of at startup.
/// </summary>
public sealed class FixedWindowLimitOptions
{
    [Range(1, int.MaxValue)]
    public int PermitLimit { get; init; }

    [Range(1, int.MaxValue)]
    public int WindowInSeconds { get; init; }
}
