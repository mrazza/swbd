using Microsoft.Extensions.Logging;

namespace Switchboard.Daemon;

/// <summary>
/// Source-generated structured log messages for <c>Switchboard.Daemon</c>.
/// </summary>
internal static partial class Log {
  /// <summary>Logs an unhandled fatal error from the daemon host loop.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Daemon failed: {Message}")]
  public static partial void DaemonFailed(ILogger logger, Exception exception, string message);

  /// <summary>Logs an unhandled error during live input inspection.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Inspect failed: {Message}")]
  public static partial void InspectFailed(ILogger logger, Exception exception, string message);
}
