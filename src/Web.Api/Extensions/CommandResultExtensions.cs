using SharedKernel.Notifications;
using SharedKernel.Results;
using Web.Api.Http;

namespace Web.Api.Extensions;

/// <summary>
/// Turns a <see cref="CommandResult"/> into the HTTP response: the result itself is the body
/// (<c>{ success, data, notifications, traceId }</c>) and the notifications decide the status code.
/// </summary>
public static class CommandResultExtensions
{
    // When notifications of different types are mixed, the first match in this list wins.
    private static readonly (NotificationType Type, int StatusCode)[] StatusCodePrecedence =
    [
        (NotificationType.Failure, StatusCodes.Status500InternalServerError),
        (NotificationType.Unauthorized, StatusCodes.Status401Unauthorized),
        (NotificationType.Forbidden, StatusCodes.Status403Forbidden),
        (NotificationType.NotFound, StatusCodes.Status404NotFound),
        (NotificationType.Conflict, StatusCodes.Status409Conflict),
        (NotificationType.BusinessRule, StatusCodes.Status400BadRequest),
        (NotificationType.Validation, StatusCodes.Status400BadRequest)
    ];

    public static IResult ToHttpResult(this CommandResult result, int successStatusCode = StatusCodes.Status200OK)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new CommandResultHttpResult(result, GetStatusCode(result, successStatusCode), location: null);
    }

    /// <summary>
    /// 201 with the <c>Location</c> of the created resource, read from the endpoint named <paramref name="routeName"/>;
    /// a failure is answered like any other.
    /// </summary>
    public static IResult ToCreatedHttpResult<TData>(
        this CommandResult<TData> result,
        HttpContext httpContext,
        string routeName,
        Func<TData, object> routeValues)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(routeValues);

        if (!result.Success)
        {
            return result.ToHttpResult();
        }

        string? location = httpContext.RequestServices.GetRequiredService<LinkGenerator>()
            .GetPathByName(httpContext, routeName, routeValues(result.Data!));

        return new CommandResultHttpResult(result, StatusCodes.Status201Created, location);
    }

    private static int GetStatusCode(CommandResult result, int successStatusCode)
    {
        if (result.Success)
        {
            return successStatusCode;
        }

        foreach ((NotificationType type, int statusCode) in StatusCodePrecedence)
        {
            if (result.Notifications.Any(notification => notification.Type == type))
            {
                return statusCode;
            }
        }

        return StatusCodes.Status400BadRequest;
    }
}
