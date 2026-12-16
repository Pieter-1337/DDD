using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace BuildingBlocks.Infrastructure.Wolverine.Middleware;

/// <summary>
/// Warns about messages whose validation plus handler took longer than the threshold.
/// Wolverine creates one instance per handled message.
/// </summary>
public class PerformanceMiddleware
{
    public const int ThresholdMilliseconds = 500;

    private long _startedAt;

    public void Before() => _startedAt = Stopwatch.GetTimestamp();

    public void After(Envelope envelope, ILogger<PerformanceMiddleware> logger)
    {
        var elapsedMilliseconds = (long)Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;
        if (elapsedMilliseconds > ThresholdMilliseconds)
        {
            logger.LogWarning(
                "Long running request: {RequestName} ({ElapsedMilliseconds}ms)",
                envelope.Message?.GetType().Name,
                elapsedMilliseconds);
        }
    }
}
