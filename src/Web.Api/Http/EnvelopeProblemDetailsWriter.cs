using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SharedKernel.Notifications;
using SharedKernel.Results;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Web.Api.Http;

/// <summary>
/// Gives the standard envelope to every error response the framework produces through
/// <see cref="IProblemDetailsService"/>: the status code pages (401 from the JWT handler, 403 from a policy, 404 for an
/// unknown route, 405…) and any framework component that reports a problem, such as the built-in validation.
/// </summary>
/// <remarks>Registered before <c>AddProblemDetails</c>, so it is asked first and the default writer never runs.</remarks>
internal sealed class EnvelopeProblemDetailsWriter(IOptions<HttpJsonOptions> jsonOptions) : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context) => true;

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        HttpContext httpContext = context.HttpContext;
        int statusCode = context.ProblemDetails.Status ?? httpContext.Response.StatusCode;

        var envelope = CommandResult.Fail(ToNotifications(context.ProblemDetails, statusCode));

        return new ValueTask(httpContext.Response.WriteAsJsonAsync(
            envelope,
            jsonOptions.Value.SerializerOptions,
            "application/json; charset=utf-8",
            httpContext.RequestAborted));
    }

    private static IEnumerable<Notification> ToNotifications(ProblemDetails problem, int statusCode)
    {
        // A validation problem carries a message per field: one notification each, keyed like FluentValidation's.
        if (problem is HttpValidationProblemDetails { Errors.Count: > 0 } validation)
        {
            return validation.Errors.SelectMany(error =>
                error.Value.Select(message => Notification.Validation(error.Key, message)));
        }

        return [ToNotification(statusCode)];
    }

    private static Notification ToNotification(int statusCode) => statusCode switch
    {
        StatusCodes.Status401Unauthorized => Notification.Unauthorized(
            "Request.Unauthorized",
            "Autenticação necessária, ou o token de acesso é inválido ou expirou."),
        StatusCodes.Status403Forbidden => Notification.Forbidden(
            "Request.Forbidden",
            "Você não tem permissão para realizar esta ação."),
        StatusCodes.Status404NotFound => Notification.NotFound(
            "Request.NotFound",
            "O recurso solicitado não existe."),
        StatusCodes.Status405MethodNotAllowed => Notification.Validation(
            "Request.MethodNotAllowed",
            "O método HTTP não é permitido para este recurso."),
        >= StatusCodes.Status500InternalServerError => Notification.Failure(
            "Server.Failure",
            "Ocorreu um erro inesperado."),
        _ => Notification.Validation(
            "Request.Invalid",
            "A requisição não pôde ser processada.")
    };
}
