using MatchdayHub.Infrastructure.Aggregator;
using MatchdayHub.Infrastructure.Ingestion;
using MatchdayHub.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatchdayHub.UnitTests;

public class MatchPollerTests
{
    [Fact]
    public async Task Fixture_sync_runs_again_after_the_configured_interval()
    {
        await using var host = PollerHost.Create(new IngestionOptions
        {
            PollIntervalSeconds = 1,
            SyncFixturesOnStart = true,
            FixtureSyncIntervalSeconds = 1,
        });

        await host.Poller.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => host.Client.MatchCalls >= 2, TimeSpan.FromSeconds(6));
        await host.Poller.StopAsync(CancellationToken.None);

        Assert.True(host.Client.MatchCalls >= 2);
        Assert.True(host.Client.LiveCalls >= 1);
    }

    [Fact]
    public async Task Periodic_sync_is_disabled_when_the_interval_is_zero()
    {
        await using var host = PollerHost.Create(new IngestionOptions
        {
            PollIntervalSeconds = 1,
            SyncFixturesOnStart = true,
            FixtureSyncIntervalSeconds = 0,
        });

        await host.Poller.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => host.Client.LiveCalls >= 2, TimeSpan.FromSeconds(6));
        await host.Poller.StopAsync(CancellationToken.None);

        Assert.Equal(1, host.Client.MatchCalls);
        Assert.True(host.Client.LiveCalls >= 2);
    }

    [Fact]
    public async Task Failed_fixture_sync_does_not_stop_polling_and_is_retried()
    {
        await using var host = PollerHost.Create(new IngestionOptions
        {
            PollIntervalSeconds = 1,
            SyncFixturesOnStart = true,
            FixtureSyncIntervalSeconds = 1,
        });
        host.Client.FailMatchesUntilCall = 2;

        await host.Poller.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => host.Client.MatchCalls >= 2 && host.Client.LiveCalls >= 1, TimeSpan.FromSeconds(8));
        await host.Poller.StopAsync(CancellationToken.None);

        Assert.True(host.Client.MatchCalls >= 2);
        Assert.True(host.Client.LiveCalls >= 1);
        Assert.True(host.Client.MatchSuccesses >= 1);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    private sealed class PollerHost : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _services;

        private PollerHost(SqliteConnection connection, ServiceProvider services, MatchPoller poller, CountingAggregatorClient client)
        {
            _connection = connection;
            _services = services;
            Poller = poller;
            Client = client;
        }

        public MatchPoller Poller { get; }

        public CountingAggregatorClient Client { get; }

        public static PollerHost Create(IngestionOptions options)
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var client = new CountingAggregatorClient();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<MatchdayDbContext>(builder => builder.UseSqlite(connection));
            services.AddSingleton<IAggregatorClient>(client);
            services.AddScoped<FixtureSyncService>();
            var provider = services.BuildServiceProvider();

            using (var scope = provider.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<MatchdayDbContext>().Database.EnsureCreated();
            }

            var poller = new MatchPoller(
                provider.GetRequiredService<IServiceScopeFactory>(),
                new ChannelEventQueue(),
                Options.Create(options),
                TimeProvider.System,
                NullLogger<MatchPoller>.Instance);

            return new PollerHost(connection, provider, poller, client);
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class CountingAggregatorClient : IAggregatorClient
    {
        private int _matchCalls;
        private int _liveCalls;
        private int _matchSuccesses;

        public int FailMatchesUntilCall { get; set; }

        public int MatchCalls => _matchCalls;

        public int LiveCalls => _liveCalls;

        public int MatchSuccesses => _matchSuccesses;

        public Task<IReadOnlyList<AggregatorMatch>> GetMatchesAsync(CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _matchCalls);
            if (call < FailMatchesUntilCall)
            {
                throw new InvalidOperationException("transient fixture sync failure");
            }

            Interlocked.Increment(ref _matchSuccesses);
            return Task.FromResult<IReadOnlyList<AggregatorMatch>>([]);
        }

        public Task<IReadOnlyList<AggregatorEvent>> GetLiveEventsAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _liveCalls);
            return Task.FromResult<IReadOnlyList<AggregatorEvent>>([]);
        }
    }
}
