using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Idempotency;

/// <summary>Bound from the <c>Idempotency</c> section and validated at startup.</summary>
public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>How long a key is remembered: a repeat sent later runs as a new request.</summary>
    [Range(1, 720)]
    public int RetentionInHours { get; init; } = 24;

    /// <summary>
    /// A key whose request never completed (the process died in the middle) is handed to a new request after this
    /// long. Keep it above the slowest idempotent request, or a slow one may run twice.
    /// </summary>
    [Range(5, 3600)]
    public int InProgressTimeoutInSeconds { get; init; } = 60;
}
