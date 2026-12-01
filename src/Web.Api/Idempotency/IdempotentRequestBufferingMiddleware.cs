namespace Web.Api.Idempotency;

/// <summary>
/// Makes the body of an idempotent request readable twice: model binding reads it first, then
/// <see cref="IdempotencyFilter"/> hashes it to tell a repeat from a different request sent with the same key.
/// Only requests that carry the header, to an endpoint that honors it, pay for the buffering.
/// </summary>
internal sealed class IdempotentRequestBufferingMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Headers.ContainsKey(IdempotentEndpointMetadata.HeaderName) &&
            context.GetEndpoint()?.Metadata.GetMetadata<IdempotentEndpointMetadata>() is not null)
        {
            context.Request.EnableBuffering();
        }

        return next(context);
    }
}
