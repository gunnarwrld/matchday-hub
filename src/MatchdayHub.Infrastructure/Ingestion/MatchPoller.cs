using MatchdayHub.Domain.Enums;
using MatchdayHub.Infrastructure.Aggregator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatchdayHub.Infrastructure.Ingestion;

/// <summary>
/// Producer side of ingestion. Reconciles fixtures once on start, then polls the
/// aggregator for live events on a fixed cadence and enqueues each one. This is the
/// role a BullMQ repeatable job plays in the Node service — here it is a
/// <see cref="BackgroundService"/>. It never writes to the database directly; all
/// persistence happens in the consumer, keeping this side cheap and stateless.
/// </summary>
public sealed class MatchPoller(
    IServiceScopeFactory scopeFactory,
    IEventQueue queue,
    IOptions<IngestionOptions> options,
    TimeProvider timeProvider,
    ILogger<MatchPoller> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var interval = TimeSpan.FromSeconds(Math.Max(1, settings.PollIntervalSeconds));
        TimeSpan? syncInterval = settings.FixtureSyncIntervalSeconds > 0
            ? TimeSpan.FromSeconds(Math.Max(1, settings.FixtureSyncIntervalSeconds))
            : null;
        var lastSync = timeProvider.GetUtcNow();

        if (settings.SyncFixturesOnStart)
        {
            await RunFixtureSyncAsync(stoppingToken);
            lastSync = timeProvider.GetUtcNow();
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken);

                if (syncInterval is { } due && timeProvider.GetUtcNow() - lastSync >= due)
                {
                    await RunFixtureSyncAsync(stoppingToken);
                    lastSync = timeProvider.GetUtcNow();
                }

                await Task.Delay(interval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Poll iteration failed; will retry next tick.");
                await SafeDelayAsync(interval, stoppingToken);
            }
        }
    }

    private async Task RunFixtureSyncAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var sync = scope.ServiceProvider.GetRequiredService<FixtureSyncService>();
            await sync.SyncAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fixture sync failed.");
        }
    }

    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IAggregatorClient>();

        var events = await client.GetLiveEventsAsync(cancellationToken);
        foreach (var e in events)
        {
            MatchStatus? matchStatus = null;
            if (UpstreamMapping.TryToMatchStatus(e.MatchStatus, out var mappedStatus))
            {
                matchStatus = mappedStatus;
            }
            else
            {
                UnknownMatchStatusLog.Once(logger, e.MatchStatus);
            }

            var message = new LiveEventMessage(
                MessageId: e.UpstreamEventId,
                MatchExternalId: e.MatchExternalId,
                TeamExternalId: e.TeamExternalId,
                PlayerName: e.PlayerName,
                Type: UpstreamMapping.ToEventType(e.Type),
                Minute: e.Minute,
                HomeScore: e.HomeScore,
                AwayScore: e.AwayScore,
                MatchStatus: matchStatus);

            await queue.EnqueueAsync(message, cancellationToken);
        }
    }

    private static async Task SafeDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
