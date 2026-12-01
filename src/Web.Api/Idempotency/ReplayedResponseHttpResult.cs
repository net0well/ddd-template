using Application.Abstractions.Idempotency;

namespace Web.Api.Idempotency;

/// <summary>The stored response of an earlier request with the same idempotency key, sent again byte for byte.</summary>
internal sealed class ReplayedResponseHttpResult(IdempotentResponse response) : IResult, IStatusCodeHttpResult, IContentTypeHttpResult
{
    public int? StatusCode => response.StatusCode;

    public string ContentType => "application/json; charset=utf-8";

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.StatusCode = response.StatusCode;
        httpContext.Response.ContentType = ContentType;
        httpContext.Response.Headers[IdempotentEndpointMetadata.ReplayedHeaderName] = "true";

        if (response.Location is not null)
        {
            httpContext.Response.Headers.Location = response.Location;
        }

        await httpContext.Response.WriteAsync(response.Body, httpContext.RequestAborted);
    }
}
