using Microsoft.Extensions.Logging;

namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Source-generated structured log messages for the TeamSpeak 6 plugin.
/// </summary>
internal static partial class Log {
  /// <summary>Logs a warning when sending a <c>buttonPress</c> frame fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to send TS6 buttonPress for '{Button}': {Message}")]
  public static partial void ButtonPressSendFailed(
      ILogger logger,
      string button,
      string message);

  /// <summary>Logs a debug message when initiating a WebSocket connection to TS6.</summary>
  [LoggerMessage(Level = LogLevel.Debug, Message = "Connecting to TS6 Remote Apps at {Uri}")]
  public static partial void ConnectingToTs6(ILogger logger, Uri uri);

  /// <summary>Logs a debug message when the TS6 WebSocket connection encounters an error.</summary>
  [LoggerMessage(Level = LogLevel.Debug, Message = "TS6 WebSocket connection error: {Message}")]
  public static partial void WebSocketConnectionError(ILogger logger, string message);

  /// <summary>Logs an error for an unexpected exception in the TS6 client loop.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error in TS6 client loop.")]
  public static partial void UnexpectedClientLoopError(ILogger logger, Exception exception);

  /// <summary>Logs a debug message before waiting to reconnect to TS6.</summary>
  [LoggerMessage(Level = LogLevel.Debug, Message = "Reconnecting to TS6 in {DelayMs} ms")]
  public static partial void ReconnectingInMs(ILogger logger, int delayMs);

  /// <summary>Logs an informational message when TS6 authentication succeeds.</summary>
  [LoggerMessage(Level = LogLevel.Information, Message = "Authenticated with TS6 Remote Apps.")]
  public static partial void Authenticated(ILogger logger);

  /// <summary>Logs a warning when TS6 rejects an authentication request.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "TS6 authentication rejected (code={StatusCode}, message='{StatusMessage}').")]
  public static partial void AuthRejected(
      ILogger logger,
      string statusCode,
      string statusMessage);

  /// <summary>Logs an informational message when a stale cached API key is cleared.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Cleared cached TS6 API key; retrying authentication without key.")]
  public static partial void ClearedCachedApiKey(ILogger logger);

  /// <summary>Logs a warning when an incoming TS6 message contains invalid JSON.</summary>
  [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored invalid JSON from TS6: {Message}")]
  public static partial void IgnoredInvalidJson(ILogger logger, string message);

  /// <summary>Logs a warning when reading the cached TS6 auth file fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to read TS6 auth file '{AuthFilePath}': {Message}")]
  public static partial void FailedToReadAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  /// <summary>Logs a warning when writing the TS6 API key to the auth file fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to persist TS6 API key to '{AuthFilePath}': {Message}")]
  public static partial void FailedToPersistAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  /// <summary>Logs a warning when deleting a stale TS6 auth file fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to remove stale TS6 auth file '{AuthFilePath}': {Message}")]
  public static partial void FailedToRemoveAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  /// <summary>Logs a warning when a TS6 binding omits the required <c>button</c> value.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "TS6 binding '{BindingId}' is missing required 'button' parameter.")]
  public static partial void MissingButtonParameter(ILogger logger, string bindingId);

  /// <summary>Logs a warning when a TS6 binding specifies an unrecognized action.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Unknown TS6 action '{Action}' for binding '{BindingId}'.")]
  public static partial void UnknownAction(ILogger logger, string action, string bindingId);

  /// <summary>Logs an error when releasing a tapped TS6 virtual button fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to release TS6 tapped button '{Button}'.")]
  public static partial void FailedToReleaseTappedButton(
      ILogger logger,
      Exception exception,
      string button);
}
