namespace Application.Abstractions.Idempotency;

/// <summary>A successful response as it was sent: status code, body and, for a creation, the Location header.</summary>
public sealed record IdempotentResponse(int StatusCode, string Body, string? Location);
