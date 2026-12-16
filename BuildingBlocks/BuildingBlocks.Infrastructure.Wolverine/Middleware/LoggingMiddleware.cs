using Microsoft.Extensions.Logging;
using Wolverine;

namespace BuildingBlocks.Infrastructure.Wolverine.Middleware;

/// <summary>
/// Logs the start and the successful end of every handled message. Failures are logged by
/// Wolverine itself ("Invocation of ... failed!"), so there is no error branch here.
/// </summary>
public class LoggingMiddleware
{
    public static void Before(Envelope envelope, ILogger<LoggingMiddleware> logger)
        => logger.LogInformation("Handling {RequestName}", envelope.Message?.GetType().Name);

    public static void After(Envelope envelope, ILogger<LoggingMiddleware> logger)
        => logger.LogInformation("Handled {RequestName}", envelope.Message?.GetType().Name);
}
