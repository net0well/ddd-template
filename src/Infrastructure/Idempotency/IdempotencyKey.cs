namespace Infrastructure.Idempotency;

/// <summary>A request sent with an Idempotency-Key: claimed while it runs, then holding the response to replay.</summary>
internal sealed class IdempotencyKey
{
    /// <summary>SHA-256 of the key's scope: user, method, path and the client's key.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>SHA-256 of the query string and the body, to reject the key reused for another request.</summary>
    public string RequestHash { get; init; } = string.Empty;

    /// <summary>The current holder of the key: replaced when a repeat takes over a key whose request never completed.</summary>
    public Guid ClaimToken { get; set; }

    /// <summary><see langword="null"/> while the request runs.</summary>
    public int? StatusCode { get; set; }

    public string? ResponseBody { get; set; }

    public string? Location { get; set; }

    /// <summary>When the key was claimed — again on a takeover. Also the start of the retention.</summary>
    public DateTime CreatedOnUtc { get; set; }

    public DateTime? CompletedOnUtc { get; set; }
}
