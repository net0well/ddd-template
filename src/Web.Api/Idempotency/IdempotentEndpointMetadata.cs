namespace Web.Api.Idempotency;

/// <summary>Marks the endpoints that honor the <c>Idempotency-Key</c> header (<c>.WithIdempotency()</c>).</summary>
internal sealed class IdempotentEndpointMetadata
{
    public const string HeaderName = "Idempotency-Key";

    /// <summary>Set on a response that repeats the stored response of an earlier request.</summary>
    public const string ReplayedHeaderName = "Idempotent-Replayed";
}
