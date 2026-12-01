using System.Diagnostics;

namespace Application.Abstractions.Diagnostics;

/// <summary>Names to register in OpenTelemetry (<c>AddSource</c> / <c>AddMeter</c>) to export the use cases' telemetry.</summary>
public static class ApplicationDiagnostics
{
    /// <summary>One span per command or query, named after the request type.</summary>
    public const string ActivitySourceName = "Application";

    /// <summary>The <c>application.request.duration</c> histogram.</summary>
    public const string MeterName = "Application";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
