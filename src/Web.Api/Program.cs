using System.Globalization;
using System.Reflection;
using Application;
using Infrastructure;
using Jobs;
using Microsoft.Extensions.Options;
using Serilog;
using Web.Api;
using Web.Api.Extensions;

// Catches startup failures before the configured logger exists.
Log.Logger = new LoggerConfiguration().WriteTo.Console(formatProvider: CultureInfo.InvariantCulture).CreateLogger();

try
{
    WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

    // OTEL_SERVICE_NAME, or else the application name: the name of the logs, traces and metrics, and of the cache.
    string serviceName = builder.Configuration.GetServiceName();

    builder.AddSerilogLogging(serviceName);

    builder.Services
        .AddApplication()
        .AddPresentation()
        .AddInfrastructure(builder.Configuration)
        .AddJobs(builder.Configuration);

    builder.Services.AddSwaggerWithAuth();
    builder.Services.AddObservability(builder.Configuration, serviceName);
    builder.Services.AddForwardedHeadersInternal(builder.Configuration);
    builder.Services.AddRateLimitingInternal(builder.Configuration);
    builder.Services.AddCorsInternal(builder.Configuration);
    builder.Services.AddEndpoints(Assembly.GetExecutingAssembly());

    WebApplication app = builder.Build();

    // First: everything after it (HSTS, logs, rate limiter) must see the real client IP and scheme.
    app.UseForwardedHeaders();

    // Migrations are not applied here: run `dotnet ef database update` (see README).
    if (app.Environment.IsDevelopment())
    {
        app.UseSwaggerWithUi();
    }
    else
    {
        app.UseHsts();
    }

    // Order matters: correlation id and request logging wrap everything, so they also see handled errors.
    app.UseRequestContextLogging();
    app.UseRequestLogging(app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.Dashboard.Path);
    app.UseExceptionHandler();

    // Bodiless error responses (401, 403, 404, 405...) get the envelope through the problem details service.
    app.UseStatusCodePages();
    app.UseSecurityHeaders();
    app.UseCors();
    app.UseAuthentication();

    // After authentication, which tells whose limit it is (user or IP), and before authorization: requests over the
    // limit are turned away before permissions are looked up, and anonymous ones are limited too.
    app.UseRateLimiter();
    app.UseAuthorization();
    app.UseIdempotentRequests();

    app.MapEndpoints(app.MapGroup(EndpointExtensions.ApiRoutePrefix));
    app.MapHealthCheckEndpoints();
    app.MapJobsDashboard();

    await app.RunAsync();
}
// HostAbortedException is how the EF Core tools stop the host after reading the model; not a failure.
// Logged for the log sinks and rethrown so the process fails and tests show the real cause.
#pragma warning disable S2139
catch (Exception exception) when (exception is not HostAbortedException)
{
    Log.Fatal(exception, "Application terminated unexpectedly");
    throw;
}
#pragma warning restore S2139
finally
{
    await Log.CloseAndFlushAsync();
}
