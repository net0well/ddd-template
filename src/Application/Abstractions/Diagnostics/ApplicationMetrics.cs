using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

namespace Application.Abstractions.Diagnostics;

/// <summary>
/// Instruments of the Application layer. Built through <see cref="IMeterFactory"/>, which every .NET host registers,
/// so meters stay isolated per container (and per test host).
/// </summary>
public sealed class ApplicationMetrics
{
    // Seconds, as the OpenTelemetry semantic conventions recommend for durations; buckets from 5 ms to 10 s.
    private static readonly InstrumentAdvice<double> DurationAdvice = new()
    {
        HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10]
    };

    private readonly Histogram<double> _requestDuration;

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "IMeterFactory owns the meters it creates and disposes them with the container.")]
    public ApplicationMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter meter = meterFactory.Create(ApplicationDiagnostics.MeterName);

        _requestDuration = meter.CreateHistogram(
            "application.request.duration",
            unit: "s",
            description: "Duration of the commands and queries handled by the application.",
            advice: DurationAdvice);
    }

    internal void RecordRequest(string requestName, string requestKind, string outcome, TimeSpan duration) =>
        _requestDuration.Record(
            duration.TotalSeconds,
            new KeyValuePair<string, object?>("request.name", requestName),
            new KeyValuePair<string, object?>("request.kind", requestKind),
            new KeyValuePair<string, object?>("request.outcome", outcome));
}
