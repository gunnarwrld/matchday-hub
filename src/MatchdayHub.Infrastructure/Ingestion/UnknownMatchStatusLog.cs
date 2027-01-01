using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MatchdayHub.Infrastructure.Ingestion;

/// <summary>Logs each distinct unknown upstream status string once per process.</summary>
internal static class UnknownMatchStatusLog
{
    private static readonly ConcurrentDictionary<string, byte> Seen = new(StringComparer.Ordinal);

    public static void Once(ILogger logger, string? value)
    {
        var text = value ?? string.Empty;
        if (Seen.TryAdd(text, 0))
        {
            logger.LogWarning("Unknown upstream match status '{Status}'; status was left unchanged.", text);
        }
    }
}
