namespace Web.Api.Middleware;

// Conservative security headers for every response. HSTS is added by UseHsts() outside Development.
// Written when the response starts, not on the way in: the exception handler clears the headers of the response it
// rewrites, and error responses need them as much as any other.
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(
            static state =>
            {
                IHeaderDictionary headers = ((HttpResponse)state).Headers;

                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["X-Permitted-Cross-Domain-Policies"] = "none";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";

                return Task.CompletedTask;
            },
            context.Response);

        return next(context);
    }
}
