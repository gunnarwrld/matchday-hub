namespace MatchdayHub.Infrastructure.Ingestion;

/// <summary>Binds the <c>Ingestion</c> configuration section.</summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    /// <summary>How often the poller asks the aggregator for new live events.</summary>
    public int PollIntervalSeconds { get; set; } = 5;

    /// <summary>Run a fixture reconciliation pass when the poller starts.</summary>
    public bool SyncFixturesOnStart { get; set; } = true;

    /// <summary>
    /// How often the poller reconciles fixtures after start. Zero or less disables
    /// periodic sync. Positive values below 1 second are raised to 1 second. Each pass
    /// reads every fixture page, and an aggregator key allows 1000 requests an hour.
    /// </summary>
    public int FixtureSyncIntervalSeconds { get; set; } = 300;
}
