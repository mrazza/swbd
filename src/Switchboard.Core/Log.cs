using Microsoft.Extensions.Logging;
using Switchboard.Abstractions;

namespace Switchboard.Core;

internal static partial class Log {
  [LoggerMessage(Level = LogLevel.Information, Message = "Reloading configuration and plugins.")]
  public static partial void ReloadingConfigAndPlugins(ILogger logger);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Dispatch channel full; queued release for binding '{BindingId}' on priority " +
                "queue.")]
  public static partial void DispatchChannelFullQueuedRelease(ILogger logger, string bindingId);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Dispatch channel full; dropped {Phase} action for binding '{BindingId}'.")]
  public static partial void DispatchChannelFullDroppedAction(
      ILogger logger,
      TriggerPhase phase,
      string bindingId);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Switchboard active with {BindingCount} binding(s) and {SwallowRuleCount} " +
                "swallow rule(s).")]
  public static partial void SwitchboardActive(
      ILogger logger,
      int bindingCount,
      int swallowRuleCount);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Timed out waiting for pending plugin actions to flush.")]
  public static partial void TimedOutFlushingPluginActions(ILogger logger);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Loading configuration from '{ConfigPath}'.")]
  public static partial void LoadingConfig(ILogger logger, string configPath);

  [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
  public static partial void ConfigValidationWarning(ILogger logger, string warning);

  [LoggerMessage(Level = LogLevel.Error, Message = "{Error}")]
  public static partial void ConfigValidationError(ILogger logger, string error);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Reload requested; validating '{ConfigPath}'.")]
  public static partial void ReloadRequestedValidating(ILogger logger, string configPath);

  [LoggerMessage(Level = LogLevel.Error, Message = "Reload validation error: {Error}")]
  public static partial void ReloadValidationError(ILogger logger, string error);

  [LoggerMessage(Level = LogLevel.Error, Message = "Reload aborted; keeping active configuration.")]
  public static partial void ReloadAborted(ILogger logger);

  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to load candidate configuration; keeping active configuration.")]
  public static partial void FailedToLoadCandidateConfig(ILogger logger, Exception exception);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Plugin '{PluginId}' is not loaded for binding '{BindingId}'.")]
  public static partial void PluginNotLoaded(ILogger logger, string pluginId, string bindingId);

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

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to enumerate plugin directory '{Root}': {Message}")]
  public static partial void FailedToEnumeratePluginDir(
      ILogger logger,
      string root,
      string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to enumerate assemblies in '{Subdir}': {Message}")]
  public static partial void FailedToEnumerateAssemblies(
      ILogger logger,
      string subdir,
      string message);

  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Plugin '{PluginId}' from '{AssemblyPath}' overrides '{PreviousPath}'.")]
  public static partial void PluginOverride(
      ILogger logger,
      string pluginId,
      string assemblyPath,
      string previousPath);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Configured/bound plugin '{PluginId}' was not found in plugin directories.")]
  public static partial void PluginNotFound(ILogger logger, string pluginId);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Loaded plugin '{PluginId}' v{Version} ({Name}).")]
  public static partial void LoadedPlugin(
      ILogger logger,
      string pluginId,
      Version version,
      string name);

  [LoggerMessage(Level = LogLevel.Error, Message = "Failed to initialize plugin '{PluginId}'.")]
  public static partial void FailedToInitializePlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  [LoggerMessage(Level = LogLevel.Error, Message = "Error disposing plugin '{PluginId}'.")]
  public static partial void ErrorDisposingPlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to instantiate plugin type '{TypeName}' from '{AssemblyPath}'.")]
  public static partial void FailedToInstantiatePlugin(
      ILogger logger,
      string typeName,
      string assemblyPath);

  [LoggerMessage(
      Level = LogLevel.Error,
      Message = "Failed to load plugin assembly '{AssemblyPath}'.")]
  public static partial void FailedToLoadPluginAssembly(
      ILogger logger,
      Exception exception,
      string assemblyPath);

  [LoggerMessage(Level = LogLevel.Error, Message = "Error disposing failed plugin '{PluginId}'.")]
  public static partial void ErrorDisposingFailedPlugin(
      ILogger logger,
      Exception exception,
      string pluginId);

  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Skipping '{DllPath}' during plugin discovery: {Message}")]
  public static partial void SkippingAssemblyDuringDiscovery(
      ILogger logger,
      string dllPath,
      string message);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Unexpected error inspecting '{DllPath}': {Message}")]
  public static partial void UnexpectedErrorInspectingAssembly(
      ILogger logger,
      string dllPath,
      string message);
}
