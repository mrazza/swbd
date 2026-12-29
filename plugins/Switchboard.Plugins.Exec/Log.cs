using Microsoft.Extensions.Logging;

namespace Switchboard.Plugins.Exec;

/// <summary>
/// Source-generated structured log messages for the command execution plugin.
/// </summary>
internal static partial class Log {
  /// <summary>Logs a warning when <c>defaultShell</c> is empty and falls back to default.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Config 'defaultShell' is empty; using '{DefaultShell}'.")]
  public static partial void EmptyDefaultShell(ILogger logger, string defaultShell);

  /// <summary>Logs a warning when <c>defaultShell</c> is not a JSON string.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Config 'defaultShell' must be a string; using '{DefaultShell}'.")]
  public static partial void NonStringDefaultShell(ILogger logger, string defaultShell);

  /// <summary>Logs a warning when a binding invokes an unsupported exec action.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Unsupported action '{Action}' for binding '{BindingId}'.")]
  public static partial void UnsupportedAction(ILogger logger, string action, string bindingId);

  /// <summary>Logs an error when a binding lacks a JSON <c>params</c> object.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Binding '{BindingId}' is missing required 'params' object.")]
  public static partial void MissingParamsObject(ILogger logger, string bindingId);

  /// <summary>Logs a warning when <c>workingDirectory</c> is not a JSON string.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' has non-string 'workingDirectory'; ignoring.")]
  public static partial void NonStringWorkingDirectory(ILogger logger, string bindingId);

  /// <summary>Logs a warning when <c>args</c> is not a JSON array.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' has non-array 'args'; ignoring.")]
  public static partial void NonArrayArgs(ILogger logger, string bindingId);

  /// <summary>Logs a warning when an element in <c>args</c> is not a JSON string.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' contains non-string item in 'args'; skipping.")]
  public static partial void NonStringArgItem(ILogger logger, string bindingId);

  /// <summary>Logs a warning when an <c>env</c> property value is not a JSON string.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' env entry '{EnvName}' must be a string.")]
  public static partial void NonStringEnvEntry(ILogger logger, string bindingId, string envName);

  /// <summary>Logs a warning when <c>env</c> is not a JSON object.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' has non-object 'env'; ignoring.")]
  public static partial void NonObjectEnv(ILogger logger, string bindingId);

  /// <summary>Logs a warning when <c>phase</c> is not a JSON string.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' has non-string 'phase'; ignoring invocation.")]
  public static partial void NonStringPhase(ILogger logger, string bindingId);

  /// <summary>Logs a warning when <c>phase</c> does not match a valid phase value.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' has invalid 'phase' value '{RawPhase}'; " +
                "expected 'pressed', 'released', or 'both'.")]
  public static partial void InvalidPhaseValue(ILogger logger, string bindingId, string rawPhase);

  /// <summary>Logs an error when a binding lacks a non-empty <c>command</c> string.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Binding '{BindingId}' requires a non-empty string 'command'.")]
  public static partial void MissingCommand(ILogger logger, string bindingId);

  /// <summary>Logs a warning when a boolean binding property has a non-boolean value.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' property '{PropertyName}' must be a boolean; " +
                "using '{DefaultValue}'.")]
  public static partial void NonBooleanProperty(
      ILogger logger,
      string bindingId,
      string propertyName,
      bool defaultValue);

  /// <summary>Logs an error when launching the configured command throws an exception.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Binding '{BindingId}' failed to start command '{Command}'.")]
  public static partial void FailedToStartCommand(
      ILogger logger,
      Exception exception,
      string bindingId,
      string command);

  /// <summary>Logs a warning when starting a command returns no new process handle.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' did not launch a new process instance.")]
  public static partial void ProcessDidNotLaunch(ILogger logger, string bindingId);

  /// <summary>Logs a warning when awaiting a background process exit fails.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Binding '{BindingId}' error waiting for '{Command}' to exit: {Message}")]
  public static partial void ErrorWaitingForProcess(
      ILogger logger,
      string bindingId,
      string command,
      string message);
}
