using Application.Abstractions.Data;
using Microsoft.AspNetCore.Diagnostics;
using SharedKernel.Notifications;
using SharedKernel.Results;

namespace Web.Api.Http;

/// <summary>
/// Last line of defense: turns unhandled exceptions into the standard response envelope.
/// Expected failures never get here — they are notifications.
/// </summary>
internal sealed partial class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        (int statusCode, Notification notification) = Map(exception);

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            LogUnhandledException(logger, exception);
        }
        else
        {
            LogRequestFailed(logger, exception, statusCode);
        }

        httpContext.Response.StatusCode = statusCode;

        await httpContext.Response.WriteAsJsonAsync(CommandResult.Fail(notification), cancellationToken);

        return true;
    }

    private static (int StatusCode, Notification Notification) Map(Exception exception) => exception switch
    {
        // Malformed JSON, missing body, wrong route/query value types, unsupported content type.
        BadHttpRequestException badRequest => (
            badRequest.StatusCode,
            Notification.Validation("Request.Invalid", "A requisição está malformada ou tem valores inválidos.")),

        DataConflictException conflict => (
            StatusCodes.Status409Conflict,
            Notification.Conflict("Request.Conflict", conflict.Message)),

        _ => (
            StatusCodes.Status500InternalServerError,
            Notification.Failure("Server.Failure", "Ocorreu um erro inesperado."))
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request failed with status {StatusCode}")]
    private static partial void LogRequestFailed(ILogger logger, Exception exception, int statusCode);
}
