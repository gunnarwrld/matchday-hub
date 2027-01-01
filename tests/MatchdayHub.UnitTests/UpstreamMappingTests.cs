using MatchdayHub.Domain.Enums;
using MatchdayHub.Infrastructure.Ingestion;

namespace MatchdayHub.UnitTests;

public class UpstreamMappingTests
{
    [Theory]
    [InlineData("SCHEDULED")]
    [InlineData("NS")]
    [InlineData("TBD")]
    [InlineData("POSTPONED")]
    [InlineData("TIMED")]
    [InlineData("NOT_STARTED")]
    [InlineData("CANCELLED")]
    [InlineData("CANCELED")]
    [InlineData("SUSPENDED")]
    [InlineData(" scheduled ")]
    [InlineData("Timed")]
    public void Known_scheduled_statuses_map_to_Scheduled(string value)
    {
        Assert.True(UpstreamMapping.TryToMatchStatus(value, out var status));
        Assert.Equal(MatchStatus.Scheduled, status);
    }

    [Theory]
    [InlineData("LIVE")]
    [InlineData("IN_PLAY")]
    [InlineData("PAUSED")]
    [InlineData("HT")]
    [InlineData("1H")]
    [InlineData("2H")]
    [InlineData("ET")]
    [InlineData("BT")]
    [InlineData("P")]
    [InlineData(" live ")]
    [InlineData("in_play")]
    [InlineData("EXTRA_TIME")]
    [InlineData("PENALTY_SHOOTOUT")]
    public void Known_live_statuses_map_to_Live(string value)
    {
        Assert.True(UpstreamMapping.TryToMatchStatus(value, out var status));
        Assert.Equal(MatchStatus.Live, status);
    }

    [Theory]
    [InlineData("FINISHED")]
    [InlineData("FT")]
    [InlineData("AET")]
    [InlineData("PEN")]
    [InlineData("MATCH FINISHED")]
    [InlineData("AWARDED")]
    [InlineData(" finished ")]
    public void Known_finished_statuses_map_to_Finished(string value)
    {
        Assert.True(UpstreamMapping.TryToMatchStatus(value, out var status));
        Assert.Equal(MatchStatus.Finished, status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("WEIRD")]
    [InlineData("UNKNOWN_STATUS")]
    public void Unknown_null_or_empty_status_is_kept_apart(string? value)
    {
        Assert.False(UpstreamMapping.TryToMatchStatus(value, out var status));
        Assert.NotEqual(MatchStatus.Live, status);
    }

    [Theory]
    [InlineData("GOAL", MatchEventType.Goal)]
    [InlineData("YELLOW_CARD", MatchEventType.YellowCard)]
    [InlineData("YELLOW CARD", MatchEventType.YellowCard)]
    [InlineData("RED_CARD", MatchEventType.RedCard)]
    [InlineData("RED CARD", MatchEventType.RedCard)]
    [InlineData("SUBSTITUTION", MatchEventType.Substitution)]
    [InlineData("SUBST", MatchEventType.Substitution)]
    [InlineData("VAR", MatchEventType.Var)]
    [InlineData("SOMETHING", MatchEventType.Unknown)]
    [InlineData(null, MatchEventType.Unknown)]
    public void Event_types_map_to_the_closed_enum(string? value, MatchEventType expected)
    {
        Assert.Equal(expected, UpstreamMapping.ToEventType(value));
    }
}
