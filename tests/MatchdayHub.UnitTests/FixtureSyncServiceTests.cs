using MatchdayHub.Domain.Enums;
using MatchdayHub.Infrastructure.Aggregator;
using MatchdayHub.Infrastructure.Ingestion;
using MatchdayHub.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchdayHub.UnitTests;

public class FixtureSyncServiceTests
{
    [Fact]
    public async Task SyncAsync_advances_complete_snapshots_but_ignores_stale_status_and_scores()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient();
        var service = new FixtureSyncService(db, client, NullLogger<FixtureSyncService>.Instance);

        client.Matches = [Fixture("LIVE", 1, 0)];
        await service.SyncAsync();

        client.Matches = [Fixture("LIVE", 2, 0)];
        await service.SyncAsync();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Live, match.Status);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(0, match.AwayScore);

        client.Matches = [Fixture("LIVE", 1, 0)]; // older poll must not undo a live event
        await service.SyncAsync();
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(0, match.AwayScore);

        client.Matches = [Fixture("FINISHED", 2, 0)];
        await service.SyncAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);

        client.Matches = [Fixture("LIVE", 1, 0)]; // completed state must not regress
        await service.SyncAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
    }

    [Fact]
    public async Task SyncAsync_stores_zero_for_a_new_fixture_without_a_score()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient { Matches = [Fixture("TIMED", null, null)] };
        var service = new FixtureSyncService(db, client, NullLogger<FixtureSyncService>.Instance);

        await service.SyncAsync();

        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Scheduled, match.Status);
        Assert.Equal(0, match.HomeScore);
    }

    [Fact]
    public async Task SyncAsync_keeps_the_stored_score_when_the_upstream_score_is_missing()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient { Matches = [Fixture("IN_PLAY", 2, 1)] };
        var service = new FixtureSyncService(db, client, NullLogger<FixtureSyncService>.Instance);
        await service.SyncAsync();

        client.Matches = [Fixture("FINISHED", null, null)];
        await service.SyncAsync();

        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
    }

    [Fact]
    public async Task SyncAsync_keeps_the_stored_kickoff_when_a_later_poll_has_no_date()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var kickoff = new DateTimeOffset(2026, 11, 10, 18, 0, 0, TimeSpan.Zero);
        var client = new MutableAggregatorClient { Matches = [Fixture("LIVE", 1, 0)] };
        var service = new FixtureSyncService(db, client, NullLogger<FixtureSyncService>.Instance);
        await service.SyncAsync();

        client.Matches = [Fixture("LIVE", 2, 0, kickoffUtc: null)];
        await service.SyncAsync();

        var match = await db.Matches.SingleAsync();
        Assert.Equal(kickoff, match.KickoffUtc);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(0, match.AwayScore);
    }

    [Fact]
    public async Task SyncAsync_skips_a_new_undated_fixture_until_a_date_arrives()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient { Matches = [Fixture("TIMED", null, null, kickoffUtc: null)] };
        var logger = new CapturingLogger();
        var service = new FixtureSyncService(db, client, logger);

        await service.SyncAsync();

        Assert.Equal(0, await db.Matches.CountAsync());
        Assert.Equal(0, await db.Competitions.CountAsync());
        Assert.Equal(0, await db.Teams.CountAsync());
        Assert.Contains(logger.Warnings, w => w.Contains("1001"));

        client.Matches = [Fixture("TIMED", null, null)];
        await service.SyncAsync();

        var match = await db.Matches.SingleAsync();
        Assert.Equal(1001, match.ExternalId);
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 18, 0, 0, TimeSpan.Zero), match.KickoffUtc);
    }

    [Fact]
    public async Task SyncAsync_skips_a_new_fixture_with_an_unknown_status()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient { Matches = [Fixture("WEIRD-NEW", 0, 0)] };
        var logger = new CapturingLogger();
        var service = new FixtureSyncService(db, client, logger);

        await service.SyncAsync();

        Assert.Equal(0, await db.Matches.CountAsync());
        Assert.Contains(logger.Warnings, w => w.Contains("WEIRD-NEW"));
    }

    [Fact]
    public async Task SyncAsync_keeps_the_old_status_when_the_upstream_value_is_unknown_then_recovers()
    {
        using var harness = new SqliteHarness();
        await using var db = harness.NewContext();
        var client = new MutableAggregatorClient();
        var logger = new CapturingLogger();
        var service = new FixtureSyncService(db, client, logger);

        client.Matches = [Fixture("LIVE", 1, 0)];
        await service.SyncAsync();

        client.Matches = [Fixture("WEIRD-KEEP", 2, 0)];
        await service.SyncAsync();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Live, match.Status);
        Assert.Equal(1, match.HomeScore);
        Assert.Contains(logger.Warnings, w => w.Contains("WEIRD-KEEP"));

        client.Matches = [Fixture("WEIRD-KEEP", 2, 0)];
        await service.SyncAsync();
        Assert.Equal(1, logger.Warnings.Count(w => w.Contains("WEIRD-KEEP")));

        client.Matches = [Fixture("FINISHED", 2, 0)];
        await service.SyncAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
    }

    private static AggregatorMatch Fixture(
        string status,
        int? homeScore,
        int? awayScore,
        DateTimeOffset? kickoffUtc) => new(
        ExternalId: 1001,
        CompetitionExternalId: 10,
        CompetitionName: "Test League",
        Country: "Test Country",
        Season: "2026",
        Home: new AggregatorTeamRef(20, "Home FC", "HOM", "Home Ground"),
        Away: new AggregatorTeamRef(30, "Away FC", "AWY", "Away Ground"),
        KickoffUtc: kickoffUtc,
        Status: status,
        HomeScore: homeScore,
        AwayScore: awayScore);

    private static AggregatorMatch Fixture(string status, int? homeScore, int? awayScore) =>
        Fixture(status, homeScore, awayScore, new DateTimeOffset(2026, 11, 10, 18, 0, 0, TimeSpan.Zero));

    private sealed class MutableAggregatorClient : IAggregatorClient
    {
        public IReadOnlyList<AggregatorMatch> Matches { get; set; } = [];

        public Task<IReadOnlyList<AggregatorMatch>> GetMatchesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Matches);

        public Task<IReadOnlyList<AggregatorEvent>> GetLiveEventsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AggregatorEvent>>([]);
    }

    private sealed class CapturingLogger : ILogger<FixtureSyncService>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
