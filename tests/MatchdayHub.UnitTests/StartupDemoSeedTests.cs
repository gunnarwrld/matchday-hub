using MatchdayHub.Infrastructure.Demo;

namespace MatchdayHub.UnitTests;

public class StartupDemoSeedTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Demo_seed_runs_only_when_startup_seeding_and_the_fake_aggregator_are_both_on(
        bool seedOnStartup, bool useFake, bool expected)
    {
        Assert.Equal(expected, DemoDataSeeder.ShouldSeed(seedOnStartup, useFake));
    }
}
