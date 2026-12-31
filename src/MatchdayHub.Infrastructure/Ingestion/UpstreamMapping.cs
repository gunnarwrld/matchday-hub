using MatchdayHub.Domain.Enums;

namespace MatchdayHub.Infrastructure.Ingestion;

/// <summary>
/// Normalises the aggregator's free-form status/event strings into our closed enums.
/// Centralised so the poller, seeder, and tests all agree on the mapping.
/// </summary>
public static class UpstreamMapping
{
    public static bool TryToMatchStatus(string? value, out MatchStatus status)
    {
        switch (value?.Trim().ToUpperInvariant())
        {
            case "SCHEDULED" or "NS" or "TBD" or "POSTPONED" or "TIMED" or "NOT_STARTED"
                or "CANCELLED" or "CANCELED" or "SUSPENDED":
                status = MatchStatus.Scheduled;
                return true;
            case "LIVE" or "IN_PLAY" or "PAUSED" or "HT" or "1H" or "2H" or "ET" or "BT" or "P"
                or "EXTRA_TIME" or "PENALTY_SHOOTOUT":
                status = MatchStatus.Live;
                return true;
            case "FINISHED" or "FT" or "AET" or "PEN" or "MATCH FINISHED" or "AWARDED":
                status = MatchStatus.Finished;
                return true;
            default:
                status = default;
                return false;
        }
    }

    public static MatchEventType ToEventType(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "GOAL" => MatchEventType.Goal,
        "YELLOW_CARD" or "YELLOW CARD" => MatchEventType.YellowCard,
        "RED_CARD" or "RED CARD" => MatchEventType.RedCard,
        "SUBSTITUTION" or "SUBST" => MatchEventType.Substitution,
        "VAR" => MatchEventType.Var,
        _ => MatchEventType.Unknown,
    };
}
