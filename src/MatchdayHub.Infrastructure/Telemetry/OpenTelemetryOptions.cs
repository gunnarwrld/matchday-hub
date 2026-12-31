namespace MatchdayHub.Infrastructure.Telemetry;

/// <summary>Binds the <c>OpenTelemetry</c> configuration section. Off unless Enabled is true.</summary>
public sealed class OpenTelemetryOptions
{
    public const string SectionName = "OpenTelemetry";

    /// <summary>When false, no tracer, meter, or log exporter is registered.</summary>
    public bool Enabled { get; set; }

    /// <summary>OTLP collector endpoint. Used only when Enabled is true and this value is set.</summary>
    public string? OtlpEndpoint { get; set; }
}
