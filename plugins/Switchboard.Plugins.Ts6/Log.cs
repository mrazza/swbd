using Microsoft.Extensions.Logging;

namespace Switchboard.Plugins.Ts6;

internal static partial class Log {
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to send TS6 buttonPress for '{Button}': {Message}")]
  public static partial void ButtonPressSendFailed(
      ILogger logger,
      string button,
      string message);

  [LoggerMessage(Level = LogLevel.Debug, Message = "Connecting to TS6 Remote Apps at {Uri}")]
  public static partial void ConnectingToTs6(ILogger logger, Uri uri);

  [LoggerMessage(Level = LogLevel.Debug, Message = "TS6 WebSocket connection error: {Message}")]
  public static partial void WebSocketConnectionError(ILogger logger, string message);

  [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error in TS6 client loop.")]
  public static partial void UnexpectedClientLoopError(ILogger logger, Exception exception);

  [LoggerMessage(Level = LogLevel.Debug, Message = "Reconnecting to TS6 in {DelayMs} ms")]
  public static partial void ReconnectingInMs(ILogger logger, int delayMs);

  [LoggerMessage(Level = LogLevel.Information, Message = "Authenticated with TS6 Remote Apps.")]
  public static partial void Authenticated(ILogger logger);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "TS6 authentication rejected (code={StatusCode}, message='{StatusMessage}').")]
  public static partial void AuthRejected(
      ILogger logger,
      string statusCode,
      string statusMessage);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Cleared cached TS6 API key; retrying authentication without key.")]
  public static partial void ClearedCachedApiKey(ILogger logger);

  [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored invalid JSON from TS6: {Message}")]
  public static partial void IgnoredInvalidJson(ILogger logger, string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to read TS6 auth file '{AuthFilePath}': {Message}")]
  public static partial void FailedToReadAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to persist TS6 API key to '{AuthFilePath}': {Message}")]
  public static partial void FailedToPersistAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to remove stale TS6 auth file '{AuthFilePath}': {Message}")]
  public static partial void FailedToRemoveAuthFile(
      ILogger logger,
      string authFilePath,
      string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "TS6 binding '{BindingId}' is missing required 'button' parameter.")]
  public static partial void MissingButtonParameter(ILogger logger, string bindingId);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Unknown TS6 action '{Action}' for binding '{BindingId}'.")]
  public static partial void UnknownAction(ILogger logger, string action, string bindingId);

  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to release TS6 tapped button '{Button}'.")]
  public static partial void FailedToReleaseTappedButton(
      ILogger logger,
      Exception exception,
      string button);
}
