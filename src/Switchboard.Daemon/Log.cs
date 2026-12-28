using Microsoft.Extensions.Logging;

namespace Switchboard.Daemon;

internal static partial class Log {
  [LoggerMessage(Level = LogLevel.Error, Message = "Daemon failed: {Message}")]
  public static partial void DaemonFailed(ILogger logger, Exception exception, string message);

  [LoggerMessage(Level = LogLevel.Error, Message = "Inspect failed: {Message}")]
  public static partial void InspectFailed(ILogger logger, Exception exception, string message);
}
