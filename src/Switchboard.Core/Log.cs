using Microsoft.Extensions.Logging;
using Switchboard.Abstractions;

namespace Switchboard.Core;

/// <summary>
/// Source-generated structured log messages for <c>Switchboard.Core</c>.
/// </summary>
internal static partial class Log {
  /// <summary>Logs that configuration and plugins are being reloaded.</summary>
  [LoggerMessage(Level = LogLevel.Information, Message = "Reloading configuration and plugins.")]
  public static partial void ReloadingConfigAndPlugins(ILogger logger);

  /// <summary>Logs that a release action used the priority queue due to a full channel.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Dispatch channel full; queued release for binding '{BindingId}' on priority " +
                "queue.")]
  public static partial void DispatchChannelFullQueuedRelease(ILogger logger, string bindingId);

  /// <summary>Logs that an action was dropped because the dispatch channel was full.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Dispatch channel full; dropped {Phase} action for binding '{BindingId}'.")]
  public static partial void DispatchChannelFullDroppedAction(
      ILogger logger,
      TriggerPhase phase,
      string bindingId);

  /// <summary>Logs active binding and swallow rule counts when the daemon starts.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Switchboard active with {BindingCount} binding(s) and {SwallowRuleCount} " +
                "swallow rule(s).")]
  public static partial void SwitchboardActive(
      ILogger logger,
      int bindingCount,
      int swallowRuleCount);

  /// <summary>Logs a timeout while waiting for pending plugin actions to flush.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Timed out waiting for pending plugin actions to flush.")]
  public static partial void TimedOutFlushingPluginActions(ILogger logger);

  /// <summary>Logs the configuration file path being loaded.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Loading configuration from '{ConfigPath}'.")]
  public static partial void LoadingConfig(ILogger logger, string configPath);

  /// <summary>Logs a configuration validation warning.</summary>
  [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
  public static partial void ConfigValidationWarning(ILogger logger, string warning);

  /// <summary>Logs a configuration validation error.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "{Error}")]
  public static partial void ConfigValidationError(ILogger logger, string error);

  /// <summary>Logs that a reload was requested and candidate config validation started.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Reload requested; validating '{ConfigPath}'.")]
  public static partial void ReloadRequestedValidating(ILogger logger, string configPath);

  /// <summary>Logs a validation error encountered during configuration reload.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Reload validation error: {Error}")]
  public static partial void ReloadValidationError(ILogger logger, string error);

  /// <summary>Logs that a configuration reload was aborted while keeping active state.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Reload aborted; keeping active configuration.")]
  public static partial void ReloadAborted(ILogger logger);

  /// <summary>Logs a failure to load candidate configuration during reload.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to load candidate configuration; keeping active configuration.")]
  public static partial void FailedToLoadCandidateConfig(ILogger logger, Exception exception);

  /// <summary>Logs that a binding's target plugin is not currently loaded.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Plugin '{PluginId}' is not loaded for binding '{BindingId}'.")]
  public static partial void PluginNotLoaded(ILogger logger, string pluginId, string bindingId);

  /// <summary>Logs an unhandled exception thrown while executing a plugin action.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Plugin '{PluginId}' threw an exception executing action '{Action}' for binding " +
                "'{BindingId}'.")]
  public static partial void PluginExecutionFailed(
      ILogger logger,
      Exception exception,
      string pluginId,
      string action,
      string bindingId);

  /// <summary>Logs a failure to enumerate subdirectories in a plugin root.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to enumerate plugin directory '{Root}': {Message}")]
  public static partial void FailedToEnumeratePluginDir(
      ILogger logger,
      string root,
      string message);

  /// <summary>Logs a failure to enumerate assemblies in a plugin subdirectory.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to enumerate assemblies in '{Subdir}': {Message}")]
  public static partial void FailedToEnumerateAssemblies(
      ILogger logger,
      string subdir,
      string message);

  /// <summary>Logs that a discovered plugin assembly overrides an earlier one.</summary>
  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Plugin '{PluginId}' from '{AssemblyPath}' overrides '{PreviousPath}'.")]
  public static partial void PluginOverride(
      ILogger logger,
      string pluginId,
      string assemblyPath,
      string previousPath);

  /// <summary>Logs that a referenced plugin ID was not found during discovery.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Configured/bound plugin '{PluginId}' was not found in plugin directories.")]
  public static partial void PluginNotFound(ILogger logger, string pluginId);

  /// <summary>Logs that a plugin was successfully loaded and initialized.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Loaded plugin '{PluginId}' v{Version} ({Name}).")]
  public static partial void LoadedPlugin(
      ILogger logger,
      string pluginId,
      Version version,
      string name);

  /// <summary>Logs a failure while initializing a plugin instance.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Failed to initialize plugin '{PluginId}'.")]
  public static partial void FailedToInitializePlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  /// <summary>Logs an error encountered while disposing a loaded plugin.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Error disposing plugin '{PluginId}'.")]
  public static partial void ErrorDisposingPlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  /// <summary>Logs a failure to instantiate a discovered plugin type.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to instantiate plugin type '{TypeName}' from '{AssemblyPath}'.")]
  public static partial void FailedToInstantiatePlugin(
      ILogger logger,
      string typeName,
      string assemblyPath);

  /// <summary>Logs a failure while loading a plugin assembly from disk.</summary>
  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to load plugin assembly '{AssemblyPath}'.")]
  public static partial void FailedToLoadPluginAssembly(
      ILogger logger,
      Exception exception,
      string assemblyPath);

  /// <summary>Logs an error while disposing a plugin that failed initialization.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "Error disposing failed plugin '{PluginId}'.")]
  public static partial void ErrorDisposingFailedPlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  /// <summary>Logs that an assembly was skipped during plugin discovery.</summary>
  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Skipping '{DllPath}' during plugin discovery: {Message}")]
  public static partial void SkippingAssemblyDuringDiscovery(
      ILogger logger,
      string dllPath,
      string message);

  /// <summary>Logs an unexpected error while inspecting an assembly for plugins.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Unexpected error inspecting '{DllPath}': {Message}")]
  public static partial void UnexpectedErrorInspectingAssembly(
      ILogger logger,
      string dllPath,
      string message);
}
