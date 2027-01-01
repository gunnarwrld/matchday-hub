using MatchdayHub.Domain.Entities;
using MatchdayHub.Domain.Enums;
using MatchdayHub.Infrastructure.Persistence;
using MatchdayHub.Infrastructure.Realtime;
using MatchdayHub.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace MatchdayHub.Infrastructure.Ingestion;

/// <summary>Outcome of processing a single ingestion message.</summary>
public enum IngestionResult
{
    /// <summary>The event was new and has been persisted.</summary>
    Processed,

    /// <summary>The message had already been processed; this was a no-op.</summary>
    Skipped,

    /// <summary>The referenced match or team is unknown, so nothing was written.</summary>
    Unresolved,
}

/// <summary>
/// The idempotent heart of ingestion. Two independent guards make re-delivery a no-op:
/// a check against the <see cref="ProcessedMessage"/> ledger, and a unique index on
/// <see cref="MatchEvent.UpstreamEventId"/> that turns a racing duplicate insert into a
/// skipped <see cref="DbUpdateException"/> when the failure is that unique conflict.
/// Any other persistence error is rethrown. This is what the idempotency unit test
/// drives directly.
/// </summary>
public sealed class IngestionProcessor(
    MatchdayDbContext db,
    IMatchNotifier notifier,
    ILogger<IngestionProcessor> logger)
{
    public async Task<IngestionResult> ProcessAsync(LiveEventMessage message, CancellationToken cancellationToken = default)
    {
        using var activity = MatchdayTelemetry.ActivitySource.StartActivity("ingest");
        activity?.SetTag("matchday.message_id", message.MessageId);

        // Guard 1 — the processed-message ledger (covers any message, not just events).
        if (await db.ProcessedMessages.AnyAsync(p => p.MessageId == message.MessageId, cancellationToken))
        {
            return IngestionResult.Skipped;
        }

        var match = await db.Matches
            .FirstOrDefaultAsync(m => m.ExternalId == message.MatchExternalId, cancellationToken);
        var team = await db.Teams
            .FirstOrDefaultAsync(t => t.ExternalId == message.TeamExternalId, cancellationToken);

        if (match is null || team is null)
        {
            logger.LogWarning(
                "Cannot ingest event {MessageId}: match {MatchExt} or team {TeamExt} not found.",
                message.MessageId, message.MatchExternalId, message.TeamExternalId);
            return IngestionResult.Unresolved;
        }

        // Guard 2 — the natural key. Also protects against a ledger/event divergence.
        var alreadyStored = await db.MatchEvents
            .AnyAsync(e => e.UpstreamEventId == message.MessageId, cancellationToken);
        if (alreadyStored)
        {
            return IngestionResult.Skipped;
        }

        db.MatchEvents.Add(new MatchEvent
        {
            UpstreamEventId = message.MessageId,
            MatchId = match.Id,
            TeamId = team.Id,
            PlayerName = message.PlayerName,
            Type = message.Type,
            Minute = message.Minute,
        });

        if (!IsStaleSnapshot(match.Status, message.MatchStatus))
        {
            match.HomeScore = message.HomeScore ?? match.HomeScore;
            match.AwayScore = message.AwayScore ?? match.AwayScore;
            if (message.MatchStatus is { } incomingStatus)
            {
                match.Status = incomingStatus;
            }
        }

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = message.MessageId,
            MessageType = nameof(LiveEventMessage),
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsDuplicateDedupe(ex))
        {
            // A concurrent delivery won the race on one of the dedupe unique indexes.
            logger.LogDebug(ex, "Duplicate ingestion for {MessageId} resolved as skip.", message.MessageId);
            return IngestionResult.Skipped;
        }

        await notifier.MatchEventAsync(
            new MatchEventBroadcast(
                match.Id, message.Type.ToString(), message.Minute, message.PlayerName,
                team.Id, match.HomeScore, match.AwayScore),
            cancellationToken);

        await notifier.ScoreUpdateAsync(
            new ScoreUpdateBroadcast(match.Id, match.HomeScore, match.AwayScore, match.Status.ToString()),
            cancellationToken);

        return IngestionResult.Processed;
    }

    /// <summary>
    /// True when <paramref name="incoming"/> is an earlier lifecycle step than
    /// <paramref name="stored"/>. Order is Scheduled, then Live, then Finished.
    /// Postponed, cancelled and similar upstream values map to Scheduled.
    /// </summary>
    public static bool IncomingStatusPrecedesStored(MatchStatus incoming, MatchStatus stored) =>
        (int)incoming < (int)stored;

    private static bool IsStaleSnapshot(MatchStatus stored, MatchStatus? incoming) =>
        incoming is { } status
            ? IncomingStatusPrecedesStored(status, stored)
            : stored == MatchStatus.Finished;

    internal static bool IsDuplicateDedupe(DbUpdateException exception)
    {
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is PostgresException postgres &&
                postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                IsDedupeConstraint(postgres.ConstraintName))
            {
                return true;
            }

            if (IsSqliteUniqueOnDedupeIndex(inner))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSqliteUniqueOnDedupeIndex(Exception inner)
    {
        // The SQLite provider is used by the unit-test harness. Infrastructure itself
        // talks to Postgres, so the SqliteException type is read without a package reference.
        if (inner.GetType().Name != "SqliteException")
        {
            return false;
        }

        var errorCode = Convert.ToInt32(inner.GetType().GetProperty("SqliteErrorCode")?.GetValue(inner));
        var extended = Convert.ToInt32(inner.GetType().GetProperty("SqliteExtendedErrorCode")?.GetValue(inner));
        return errorCode == 19 && extended is 1555 or 2067 && IsDedupeConstraint(inner.Message);
    }

    private static bool IsDedupeConstraint(string? text) =>
        text is not null &&
        (text.Contains("IX_match_events_UpstreamEventId", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("PK_processed_messages", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("match_events.UpstreamEventId", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("processed_messages.MessageId", StringComparison.OrdinalIgnoreCase));
}
