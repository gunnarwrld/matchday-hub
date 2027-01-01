using MatchdayHub.Infrastructure.Aggregator;
using MatchdayHub.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

namespace MatchdayHub.IntegrationTests;

public class StartupSeedingTests
{
    [Fact]
    public async Task Real_aggregator_mode_syncs_fixtures_without_demo_events_or_player_loads()
    {
        await using var factory = new IsolatedApiFactory(useFake: false, stubOverlappingFixtures: true);
        await factory.InitializeAsync();
        using var client = factory.CreateClient();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MatchdayDbContext>();

        Assert.True(await db.Matches.AnyAsync());
        Assert.Equal(0, await db.MatchEvents.CountAsync());
        Assert.Equal(0, await db.PlayerMatchLoads.CountAsync());
    }

    [Fact]
    public async Task Fake_aggregator_mode_seeds_demo_timelines_and_player_loads()
    {
        await using var factory = new IsolatedApiFactory(useFake: true, stubOverlappingFixtures: false);
        await factory.InitializeAsync();
        using var client = factory.CreateClient();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MatchdayDbContext>();

        Assert.True(await db.Matches.AnyAsync());
        Assert.True(await db.MatchEvents.AnyAsync());
        Assert.True(await db.PlayerMatchLoads.AnyAsync());
    }

    private sealed class IsolatedApiFactory(bool useFake, bool stubOverlappingFixtures)
        : WebApplicationFactory<Program>, IAsyncLifetime
    {
        private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("matchday")
            .WithUsername("matchday")
            .WithPassword("matchday")
            .Build();

        public async Task InitializeAsync() => await _postgres.StartAsync();

        public new async Task DisposeAsync()
        {
            await base.DisposeAsync();
            await _postgres.DisposeAsync();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
            builder.UseSetting("ConnectionStrings:Redis", string.Empty);
            builder.UseSetting("Aggregator:UseFake", useFake ? "true" : "false");
            builder.UseSetting("Ingestion:RunInApi", "false");
            builder.UseSetting("SeedOnStartup", "true");

            if (stubOverlappingFixtures)
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IAggregatorClient>();
                    services.AddSingleton<IAggregatorClient>(new OverlappingFixtureClient());
                });
            }
        }
    }

    private sealed class OverlappingFixtureClient : IAggregatorClient
    {
        public Task<IReadOnlyList<AggregatorMatch>> GetMatchesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(DemoCatalog.Matches);

        public Task<IReadOnlyList<AggregatorEvent>> GetLiveEventsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AggregatorEvent>>([]);
    }
}
