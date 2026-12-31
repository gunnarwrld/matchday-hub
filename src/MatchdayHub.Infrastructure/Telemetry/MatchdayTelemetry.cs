using System.Diagnostics;

namespace MatchdayHub.Infrastructure.Telemetry;

/// <summary>Shared activity source for ingestion and other internal work.</summary>
public static class MatchdayTelemetry
{
    public const string ActivitySourceName = "MatchdayHub";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
