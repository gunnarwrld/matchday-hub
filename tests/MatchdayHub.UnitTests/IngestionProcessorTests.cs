using System.Diagnostics;
using MatchdayHub.Domain.Entities;
using MatchdayHub.Domain.Enums;
using MatchdayHub.Infrastructure.Ingestion;
using MatchdayHub.Infrastructure.Persistence;
using MatchdayHub.Infrastructure.Realtime;
using MatchdayHub.UnitTests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace MatchdayHub.UnitTests;

public class IngestionProcessorTests
{
    private const int MatchExternalId = 9001;
    private const int HomeExternalId = 1;
    private const int AwayExternalId = 2;

    private sealed class CountingNotifier : IMatchNotifier
    {
        public int EventBroadcasts { get; private set; }

        public int ScoreBroadcasts { get; private set; }

        public List<MatchEventBroadcast> EventPayloads { get; } = [];

        public List<ScoreUpdateBroadcast> ScorePayloads { get; } = [];

        public Task MatchEventAsync(MatchEventBroadcast broadcast, CancellationToken cancellationToken = default)
        {
            EventBroadcasts++;
            EventPayloads.Add(broadcast);
            return Task.CompletedTask;
        }

        public Task ScoreUpdateAsync(ScoreUpdateBroadcast broadcast, CancellationToken cancellationToken = default)
        {
            ScoreBroadcasts++;
            ScorePayloads.Add(broadcast);
            return Task.CompletedTask;
        }
    }

    private static async Task SeedFixtureAsync(SqliteHarness harness)
    {
        await using var db = harness.NewContext();
        var competition = new Competition { ExternalId = 100, Name = "Primeira Liga", Country = "Portugal", Season = "2025/2026" };
        var home = new Team { ExternalId = HomeExternalId, Name = "FC Porto", ShortName = "POR", Stadium = "Dragão" };
        var away = new Team { ExternalId = AwayExternalId, Name = "SL Benfica", ShortName = "BEN", Stadium = "Luz" };
        db.AddRange(competition, home, away);
        db.Matches.Add(new Match
        {
            ExternalId = MatchExternalId,
            Competition = competition,
            HomeTeam = home,
            AwayTeam = away,
            KickoffUtc = DateTimeOffset.UtcNow,
            Status = MatchStatus.Live,
        });
        await db.SaveChangesAsync();
    }

    private static LiveEventMessage Goal(string id, int home, int away) => new(
        MessageId: id,
        MatchExternalId: MatchExternalId,
        TeamExternalId: HomeExternalId,
        PlayerName: "POR Striker",
        Type: MatchEventType.Goal,
        Minute: 23,
        HomeScore: home,
        AwayScore: away,
        MatchStatus: MatchStatus.Live);

    [Theory]
    [InlineData(MatchStatus.Scheduled, MatchStatus.Scheduled, false)]
    [InlineData(MatchStatus.Scheduled, MatchStatus.Live, true)]
    [InlineData(MatchStatus.Scheduled, MatchStatus.Finished, true)]
    [InlineData(MatchStatus.Live, MatchStatus.Scheduled, false)]
    [InlineData(MatchStatus.Live, MatchStatus.Live, false)]
    [InlineData(MatchStatus.Live, MatchStatus.Finished, true)]
    [InlineData(MatchStatus.Finished, MatchStatus.Scheduled, false)]
    [InlineData(MatchStatus.Finished, MatchStatus.Live, false)]
    [InlineData(MatchStatus.Finished, MatchStatus.Finished, false)]
    public void Incoming_status_precedes_stored_status_only_when_it_is_earlier(
        MatchStatus incoming, MatchStatus stored, bool expected)
    {
        Assert.Equal(expected, IngestionProcessor.IncomingStatusPrecedesStored(incoming, stored));
    }

    [Fact]
    public async Task Delayed_live_event_does_not_reopen_a_finished_match()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-ft", 2, 1) with { MatchStatus = MatchStatus.Finished, Minute = 90 });
        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-late", 1, 0) with { MatchStatus = MatchStatus.Live, Minute = 70 });

        await using var db = harness.NewContext();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
        Assert.Equal(2, await db.MatchEvents.CountAsync());
        Assert.Equal(2, await db.ProcessedMessages.CountAsync());

        Assert.Equal(2, notifier.EventBroadcasts);
        Assert.Equal(2, notifier.ScoreBroadcasts);
        Assert.All(notifier.EventPayloads, payload =>
        {
            Assert.Equal(2, payload.HomeScore);
            Assert.Equal(1, payload.AwayScore);
        });
        Assert.All(notifier.ScorePayloads, payload =>
        {
            Assert.Equal(2, payload.HomeScore);
            Assert.Equal(1, payload.AwayScore);
            Assert.Equal(nameof(MatchStatus.Finished), payload.Status);
        });
    }

    [Fact]
    public async Task Live_to_finished_transition_still_updates_the_result()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 1, 0));
        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-ft", 2, 1) with { MatchStatus = MatchStatus.Finished, Minute = 90 });

        await using var db = harness.NewContext();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
        Assert.Equal(nameof(MatchStatus.Finished), notifier.ScorePayloads[^1].Status);
        Assert.Equal(2, notifier.ScorePayloads[^1].HomeScore);
        Assert.Equal(1, notifier.ScorePayloads[^1].AwayScore);
    }

    [Fact]
    public async Task Event_without_status_does_not_change_the_score_of_a_finished_match()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-ft", 2, 1) with { MatchStatus = MatchStatus.Finished, Minute = 90 });
        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-note", 0, 0) with { MatchStatus = null, Minute = 91 });

        await using var db = harness.NewContext();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Finished, match.Status);
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
        Assert.Equal(2, await db.MatchEvents.CountAsync());
        Assert.Equal(2, notifier.ScorePayloads[^1].HomeScore);
        Assert.Equal(1, notifier.ScorePayloads[^1].AwayScore);
        Assert.Equal(nameof(MatchStatus.Finished), notifier.ScorePayloads[^1].Status);
    }

    [Fact]
    public async Task Event_without_a_score_keeps_the_stored_score()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();
        await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 2, 1));

        await NewProcessor(harness, notifier)
            .ProcessAsync(Goal("evt-2", 0, 0) with { HomeScore = null, AwayScore = null });

        await using var db = harness.NewContext();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(2, match.HomeScore);
        Assert.Equal(1, match.AwayScore);
    }

    private static IngestionProcessor NewProcessor(SqliteHarness harness, IMatchNotifier notifier) =>
        new(harness.NewContext(), notifier, NullLogger<IngestionProcessor>.Instance);

    [Fact]
    public async Task First_delivery_persists_the_event_and_updates_the_score()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        var result = await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 1, 0));

        Assert.Equal(IngestionResult.Processed, result);

        await using var db = harness.NewContext();
        Assert.Equal(1, await db.MatchEvents.CountAsync());
        Assert.Equal(1, await db.ProcessedMessages.CountAsync());
        var match = await db.Matches.SingleAsync();
        Assert.Equal(1, match.HomeScore);
        Assert.Equal(0, match.AwayScore);
        Assert.Equal(1, notifier.EventBroadcasts);
        Assert.Equal(1, notifier.ScoreBroadcasts);
    }

    [Fact]
    public async Task Stored_event_without_a_ledger_entry_is_skipped_and_leaves_the_match_unchanged()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        await using (var seed = harness.NewContext())
        {
            var match = await seed.Matches.SingleAsync();
            var team = await seed.Teams.SingleAsync(t => t.ExternalId == HomeExternalId);
            match.HomeScore = 2;
            match.AwayScore = 1;
            match.Status = MatchStatus.Live;
            seed.MatchEvents.Add(new MatchEvent
            {
                UpstreamEventId = "evt-orphan",
                MatchId = match.Id,
                TeamId = team.Id,
                PlayerName = "POR Striker",
                Type = MatchEventType.Goal,
                Minute = 23,
            });
            await seed.SaveChangesAsync();
        }

        var result = await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-orphan", 9, 9));

        Assert.Equal(IngestionResult.Skipped, result);
        Assert.Equal(0, notifier.EventBroadcasts);
        Assert.Equal(0, notifier.ScoreBroadcasts);

        await using var db = harness.NewContext();
        Assert.Equal(1, await db.MatchEvents.CountAsync());
        var stored = await db.Matches.SingleAsync();
        Assert.Equal(2, stored.HomeScore);
        Assert.Equal(1, stored.AwayScore);
        Assert.Equal(MatchStatus.Live, stored.Status);
    }

    [Fact]
    public async Task Redelivery_of_the_same_event_is_a_no_op()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        var first = await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 1, 0));
        var second = await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 1, 0));

        Assert.Equal(IngestionResult.Processed, first);
        Assert.Equal(IngestionResult.Skipped, second);

        await using var db = harness.NewContext();
        Assert.Equal(1, await db.MatchEvents.CountAsync());
        Assert.Equal(1, await db.ProcessedMessages.CountAsync());
        Assert.Equal(1, notifier.EventBroadcasts); // not re-broadcast
    }

    [Fact]
    public async Task Distinct_events_each_persist_and_advance_the_score()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-1", 1, 0));
        await NewProcessor(harness, notifier).ProcessAsync(Goal("evt-2", 2, 0));

        await using var db = harness.NewContext();
        Assert.Equal(2, await db.MatchEvents.CountAsync());
        Assert.Equal(2, notifier.EventBroadcasts);
        Assert.Equal(2, (await db.Matches.SingleAsync()).HomeScore);
    }

    [Fact]
    public async Task Unknown_match_is_reported_as_unresolved_and_writes_nothing()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        var message = Goal("evt-1", 1, 0) with { MatchExternalId = 404404 };
        var result = await NewProcessor(harness, notifier).ProcessAsync(message);

        Assert.Equal(IngestionResult.Unresolved, result);

        await using var db = harness.NewContext();
        Assert.Equal(0, await db.MatchEvents.CountAsync());
        Assert.Equal(0, await db.ProcessedMessages.CountAsync());
        Assert.Equal(0, notifier.EventBroadcasts);
    }

    [Fact]
    public async Task Unknown_match_status_on_an_event_does_not_change_the_stored_status()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();

        var message = Goal("evt-1", 1, 0) with { MatchStatus = null };
        var result = await NewProcessor(harness, notifier).ProcessAsync(message);

        Assert.Equal(IngestionResult.Processed, result);

        await using var db = harness.NewContext();
        var match = await db.Matches.SingleAsync();
        Assert.Equal(MatchStatus.Live, match.Status);
        Assert.Equal(1, match.HomeScore);
    }

    [Fact]
    public async Task Unique_dedupe_conflict_on_save_is_skipped_without_a_second_broadcast()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();
        var interceptor = new InsertDuplicateLedgerInterceptor(harness, "evt-dup");
        await using var db = ContextWith(harness, interceptor);
        var processor = new IngestionProcessor(db, notifier, NullLogger<IngestionProcessor>.Instance);

        var result = await processor.ProcessAsync(Goal("evt-dup", 1, 0));

        Assert.Equal(IngestionResult.Skipped, result);
        Assert.Equal(0, notifier.EventBroadcasts);
        Assert.Equal(0, notifier.ScoreBroadcasts);
    }

    [Fact]
    public async Task Non_unique_DbUpdateException_is_rethrown()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var notifier = new CountingNotifier();
        await using var db = ContextWith(harness, new ThrowNonUniqueSaveInterceptor());
        var processor = new IngestionProcessor(db, notifier, NullLogger<IngestionProcessor>.Instance);

        await Assert.ThrowsAsync<DbUpdateException>(() => processor.ProcessAsync(Goal("evt-fail", 1, 0)));
        Assert.Equal(0, notifier.EventBroadcasts);
    }

    [Fact]
    public async Task Processing_a_message_emits_an_ingest_trace()
    {
        using var harness = new SqliteHarness();
        await SeedFixtureAsync(harness);
        var exported = new List<Activity>();
        using var tracerProvider = Sdk.CreateTracerProviderBuilder()
            .AddSource("MatchdayHub")
            .AddInMemoryExporter(exported)
            .Build();

        var result = await NewProcessor(harness, new CountingNotifier()).ProcessAsync(Goal("evt-trace", 1, 0));
        tracerProvider.ForceFlush();

        Assert.Equal(IngestionResult.Processed, result);
        Assert.Contains(exported, activity => activity.OperationName == "ingest");
    }

    private static MatchdayDbContext ContextWith(SqliteHarness harness, IInterceptor interceptor)
    {
        var connection = harness.Connection;
        var options = new DbContextOptionsBuilder<MatchdayDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options;
        return new MatchdayDbContext(options);
    }

    private sealed class InsertDuplicateLedgerInterceptor(SqliteHarness harness, string messageId) : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            InsertDuplicate();
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            InsertDuplicate();
            return ValueTask.FromResult(result);
        }

        private void InsertDuplicate()
        {
            using var command = harness.Connection.CreateCommand();
            command.CommandText =
                "INSERT INTO processed_messages (MessageId, MessageType, ProcessedAt) VALUES ($id, $type, $at);";
            command.Parameters.AddWithValue("$id", messageId);
            command.Parameters.AddWithValue("$type", nameof(LiveEventMessage));
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
    }

    private sealed class ThrowNonUniqueSaveInterceptor : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
            throw NonUnique();

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            throw NonUnique();

        private static DbUpdateException NonUnique() =>
            new("not a duplicate", new SqliteException("NOT NULL constraint failed: matches.HomeScore", 19, 1299));
    }
}
