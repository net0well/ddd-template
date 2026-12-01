using System.Text.Json;
using Microsoft.Extensions.Options;
using SharedKernel.Results;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Web.Api.Http;

/// <summary>
/// The response envelope as an endpoint result: the status code its notifications decide, the <c>Location</c> of
/// what was created, and the API's JSON options.
/// </summary>
public sealed class CommandResultHttpResult : IResult, IStatusCodeHttpResult, IValueHttpResult, IContentTypeHttpResult
{
    internal CommandResultHttpResult(CommandResult value, int statusCode, string? location)
    {
        Value = value;
        StatusCode = statusCode;
        Location = location;
    }

    public CommandResult Value { get; }

    public int StatusCode { get; }

    public string? Location { get; }

    public string ContentType => "application/json; charset=utf-8";

    int? IStatusCodeHttpResult.StatusCode => StatusCode;

    object? IValueHttpResult.Value => Value;

    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.StatusCode = StatusCode;

        if (Location is not null)
        {
            httpContext.Response.Headers.Location = Location;
        }

        return httpContext.Response.WriteAsJsonAsync(
            Value,
            Value.GetType(),
            SerializerOptions(httpContext),
            ContentType,
            httpContext.RequestAborted);
    }

    /// <summary>The body exactly as <see cref="ExecuteAsync"/> writes it, to be replayed for an idempotent repeat.</summary>
    internal string SerializeBody(HttpContext httpContext) =>
        JsonSerializer.Serialize(Value, Value.GetType(), SerializerOptions(httpContext));

    private static JsonSerializerOptions SerializerOptions(HttpContext httpContext) =>
        httpContext.RequestServices.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
}
