using System.Diagnostics;
using System.Reflection;
using Application.Abstractions.Diagnostics;
using Infrastructure.Outbox;
using Jobs;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Web.Api.Extensions;

internal static class OpenTelemetryExtensions
{
    /// <summary>
    /// The version of the build (<c>service.version</c>): the entry assembly's informational version, e.g.
    /// <c>1.0.0+5f3c2a1</c>, if it has one.
    /// </summary>
    internal static string? ServiceVersion { get; } =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    /// <summary>
    /// Traces and metrics, under <paramref name="serviceName"/> — the name of the logs and of the cache too — and
    /// <see cref="ServiceVersion"/>.
    /// </summary>
    internal static IServiceCollection AddObservability(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName)
    {
        string jobsDashboardPath = configuration["Jobs:Dashboard:Path"] ?? "/hangfire";
        ParentBasedSampler sampler = CreateSampler(configuration);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName, serviceVersion: ServiceVersion))
            .WithTracing(tracing => tracing
                .SetSampler(sampler)
                .AddSource(
                    ApplicationDiagnostics.ActivitySourceName,
                    JobsDiagnostics.ActivitySourceName,
                    OutboxDiagnostics.ActivitySourceName)
                .AddAspNetCoreInstrumentation(options => options.Filter = httpContext =>
                    !httpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) &&
                    !httpContext.Request.Path.StartsWithSegments(jobsDashboardPath, StringComparison.OrdinalIgnoreCase))
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                .AddFusionCacheInstrumentation())
            .WithMetrics(metrics => metrics
                .AddMeter(ApplicationDiagnostics.MeterName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddFusionCacheInstrumentation());

        // Traces and metrics go to any OTLP backend (Grafana/Tempo, Aspire dashboard, Jaeger…) when
        // OTEL_EXPORTER_OTLP_ENDPOINT is set. Logs are exported by Serilog (see LoggingExtensions).
        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            services.AddOpenTelemetry().UseOtlpExporter();
        }

        return services;
    }

    // OTEL_TRACES_SAMPLER_ARG, the OpenTelemetry variable for the ratio: the share (0–1) of the traces started here
    // that are kept; 1, all of them, by default. A request that arrives with a sampling decision (traceparent) keeps
    // it, and child spans follow their parent — as with OTEL_TRACES_SAMPLER=parentbased_traceidratio. Metrics are
    // never sampled, and logs keep the trace id of every request.
    private static ParentBasedSampler CreateSampler(IConfiguration configuration)
    {
        double ratio = configuration.GetValue<double?>("OTEL_TRACES_SAMPLER_ARG") ?? 1;

        if (ratio is not (>= 0 and <= 1))
        {
            throw new InvalidOperationException("OTEL_TRACES_SAMPLER_ARG must be between 0 and 1.");
        }

        return new ParentBasedSampler(new DropParentlessClientSpansSampler(new TraceIdRatioBasedSampler(ratio)));
    }

    // A client span (database query, outgoing HTTP call) without a parent comes from background polling —
    // Hangfire checking its queues every few seconds. Dropping those keeps the traces of requests and jobs
    // visible. Every other trace that starts here is sampled by the ratio.
    private sealed class DropParentlessClientSpansSampler(Sampler sampler) : Sampler
    {
        private static readonly SamplingResult Drop = new(SamplingDecision.Drop);

        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) =>
            samplingParameters.Kind == ActivityKind.Client ? Drop : sampler.ShouldSample(samplingParameters);
    }
}
