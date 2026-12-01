using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Application.Abstractions.Authentication;
using Application.Abstractions.Idempotency;
using Microsoft.Extensions.Primitives;
using SharedKernel.Notifications;
using SharedKernel.Results;
using Web.Api.Http;

namespace Web.Api.Idempotency;

/// <summary>
/// Opt-in idempotency for POST endpoints (<c>.WithIdempotency()</c>). The first request with a given
/// <c>Idempotency-Key</c> runs and its successful response is stored; a repeat gets that response again
/// (<c>Idempotent-Replayed: true</c>) without running the operation twice. Requests without the header run normally.
/// </summary>
/// <remarks>
/// <para>
/// The key is scoped to the user, the method and the path, and kept in the database (<see cref="IIdempotencyStore"/>),
/// so it holds across every instance of the service. A repeat while the first request still runs gets 409; the key
/// reused for a different body or query string gets 422; a request that fails releases the key, so the client can fix
/// it and send it again with the same key.
/// </para>
/// <para>
/// The operation and the stored response are not one transaction. A key whose operation succeeded is never released:
/// if the process dies, or storing the response fails, before the response is stored, repeats get 409 until
/// <c>Idempotency:InProgressTimeoutInSeconds</c> has passed, and then run again.
/// </para>
/// </remarks>
internal sealed partial class IdempotencyFilter(ILogger<IdempotencyFilter> logger) : IEndpointFilter
{
    private const int MaxKeyLength = 128;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext httpContext = context.HttpContext;

        if (!httpContext.Request.Headers.TryGetValue(IdempotentEndpointMetadata.HeaderName, out StringValues values) ||
            values.FirstOrDefault() is not { Length: > 0 } idempotencyKey)
        {
            return await next(context);
        }

        if (idempotencyKey.Length > MaxKeyLength)
        {
            return Fail(
                StatusCodes.Status400BadRequest,
                Notification.Validation(
                    IdempotentEndpointMetadata.HeaderName,
                    $"A chave de idempotência deve ter no máximo {MaxKeyLength} caracteres."));
        }

        // Resolved per request: the filter instance is shared by every request to the endpoint.
        IIdempotencyStore store = httpContext.RequestServices.GetRequiredService<IIdempotencyStore>();

        string key = ScopedKey(httpContext, idempotencyKey);
        string requestHash = await HashRequestAsync(httpContext.Request);

        IdempotencyClaim claim = await store.TryClaimAsync(key, requestHash, httpContext.RequestAborted);

        switch (claim.Status)
        {
            case IdempotencyClaimStatus.Completed:
                return new ReplayedResponseHttpResult(claim.Response!);

            case IdempotencyClaimStatus.InProgress:
                return Fail(
                    StatusCodes.Status409Conflict,
                    Notification.Conflict(
                        "Request.InProgress",
                        "Uma requisição com esta chave de idempotência ainda está em andamento."));

            case IdempotencyClaimStatus.KeyReused:
                return Fail(
                    StatusCodes.Status422UnprocessableEntity,
                    Notification.Validation(
                        IdempotentEndpointMetadata.HeaderName,
                        "Esta chave de idempotência já foi usada para outra requisição."));
        }

        object? result;

        try
        {
            result = await next(context);
        }
        catch
        {
            await ReleaseAsync(store, key, claim.Token);
            throw;
        }

        if (result is CommandResultHttpResult { StatusCode: < StatusCodes.Status400BadRequest } envelope)
        {
            await CompleteAsync(
                store,
                key,
                claim.Token,
                new IdempotentResponse(envelope.StatusCode, envelope.SerializeBody(httpContext), envelope.Location));
        }
        else
        {
            await ReleaseAsync(store, key, claim.Token);
        }

        return result;
    }

    private static CommandResultHttpResult Fail(int statusCode, Notification notification) =>
        new(CommandResult.Fail(notification), statusCode, location: null);

    // Hashed: a fixed length whatever the path and the client's key, and no user id or path stored in clear.
    private static string ScopedKey(HttpContext httpContext, string idempotencyKey)
    {
        string owner = httpContext.RequestServices.GetRequiredService<IUserContext>().TryGetUserId(out Guid userId)
            ? userId.ToString()
            : "anonymous";

        string scope = $"{owner}\n{httpContext.Request.Method}\n{httpContext.Request.Path}\n{idempotencyKey}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    // The query string and the body. The body was already read by model binding: IdempotentRequestBufferingMiddleware
    // made it replayable.
    private static async Task<string> HashRequestAsync(HttpRequest request)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        hash.AppendData(Encoding.UTF8.GetBytes(request.QueryString.Value ?? string.Empty));

        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);

            try
            {
                int read;

                while ((read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            request.Body.Position = 0;
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // The operation succeeded and the client gets its response either way. Never released on failure: a retry
    // would run the operation a second time.
    private async Task CompleteAsync(IIdempotencyStore store, string key, Guid claimToken, IdempotentResponse response)
    {
        try
        {
            await store.CompleteAsync(key, claimToken, response, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogResponseNotStored(logger, exception);
        }
    }

    // Best effort, and never hides the error of the request itself: a key that cannot be released stays claimed
    // until it is handed over.
    private async Task ReleaseAsync(IIdempotencyStore store, string key, Guid claimToken)
    {
        try
        {
            await store.ReleaseAsync(key, claimToken, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogKeyNotReleased(logger, exception);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The response of an idempotent request could not be stored; repeats get 409 until the key is handed over")]
    private static partial void LogResponseNotStored(ILogger logger, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The idempotency key of a failed request could not be released; it stays claimed until it is handed over")]
    private static partial void LogKeyNotReleased(ILogger logger, Exception exception);
}
