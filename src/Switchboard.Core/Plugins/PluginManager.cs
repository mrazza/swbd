using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Core.Config;

namespace Switchboard.Core.Plugins;

/// <summary>
/// Discovers, loads, initializes, and unloads dynamic <see cref="IHotkeyPlugin"/> assemblies.
/// </summary>
public sealed class PluginManager : IAsyncDisposable {
  private sealed class LoadedPlugin(IHotkeyPlugin plugin, PluginLoadContext loadContext) {
    public IHotkeyPlugin Plugin { get; } = plugin;

    public PluginLoadContext LoadContext { get; } = loadContext;
  }

  private readonly ILoggerFactory _loggerFactory;
  private readonly ILogger _hostLogger;
  private readonly Dictionary<string, LoadedPlugin> _loadedPlugins = new(
      StringComparer.OrdinalIgnoreCase);

  /// <summary>Gets the identifiers of all currently loaded plugins.</summary>
  public IReadOnlyCollection<string> LoadedPluginIds => _loadedPlugins.Keys;

  /// <summary>
  /// Initializes a new <see cref="PluginManager"/> with an optional logger factory.
  /// </summary>
  public PluginManager(ILoggerFactory? loggerFactory = null) {
    _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
    _hostLogger = _loggerFactory.CreateLogger<PluginManager>();
  }

  /// <summary>
  /// Scans bundled, user, and configured plugin directories for <see cref="IHotkeyPlugin"/> types.
  /// </summary>
  public static IReadOnlyDictionary<string, DiscoveredPlugin> DiscoverPlugins(
      IEnumerable<string> pluginDirectories,
      string? configDirectory = null,
      ILogger? logger = null) {
    ArgumentNullException.ThrowIfNull(pluginDirectories);

    List<string> searchRoots = [
      XdgPaths.GetBundledPluginsDirectory(),
      XdgPaths.GetUserPluginsDirectory(),
    ];

    foreach (string dir in pluginDirectories) {
      if (string.IsNullOrWhiteSpace(dir)) {
        continue;
      }

      string resolved = Path.IsPathRooted(dir) || string.IsNullOrWhiteSpace(configDirectory)
          ? Path.GetFullPath(dir)
          : Path.GetFullPath(dir, configDirectory);
      searchRoots.Add(resolved);
    }

    Dictionary<string, DiscoveredPlugin> discovered = new(StringComparer.OrdinalIgnoreCase);
    bool inspectedAnyContext = false;

    foreach (string root in searchRoots) {
      if (!Directory.Exists(root)) {
        continue;
      }

      string[] subdirs;
      try {
        subdirs = Directory.GetDirectories(root);
      } catch (Exception ex) {
        Log.FailedToEnumeratePluginDir(logger ?? NullLogger.Instance, root, ex.Message);
        continue;
      }

      Array.Sort(subdirs, StringComparer.Ordinal);

      foreach (string subdir in subdirs) {
        string[] dllFiles;
        try {
          dllFiles = Directory.GetFiles(subdir, "*.dll", SearchOption.TopDirectoryOnly);
        } catch (Exception ex) {
          Log.FailedToEnumerateAssemblies(logger ?? NullLogger.Instance, subdir, ex.Message);
          continue;
        }

        Array.Sort(dllFiles, StringComparer.Ordinal);

        foreach (string dllPath in dllFiles) {
          string fileName = Path.GetFileName(dllPath);
          if (ShouldSkipAssemblyFile(fileName)) {
            continue;
          }

          inspectedAnyContext = true;
          DiscoveredPlugin? plugin = TryInspectPluginAssembly(dllPath, logger);
          if (plugin is not null) {
            if (discovered.TryGetValue(plugin.Id, out DiscoveredPlugin? previous)) {
              Log.PluginOverride(
                  logger ?? NullLogger.Instance,
                  plugin.Id,
                  plugin.AssemblyPath,
                  previous.AssemblyPath);
            }

            discovered[plugin.Id] = plugin;
          }
        }
      }
    }

    if (inspectedAnyContext) {
      CollectUnloadedContexts();
    }

    return discovered;
  }

  /// <summary>
  /// Returns the set of plugin IDs available for <paramref name="config"/>.
  /// </summary>
  public static IReadOnlySet<string> DiscoverAvailablePluginIds(
      SwitchboardConfig config,
      string? configDirectory = null,
      ILogger? logger = null) {
    ArgumentNullException.ThrowIfNull(config);

    IReadOnlyDictionary<string, DiscoveredPlugin> discovered = DiscoverPlugins(
        config.PluginDirectories,
        configDirectory,
        logger);
    return new HashSet<string>(discovered.Keys, StringComparer.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Loads and initializes all plugins referenced by bindings or configuration sections.
  /// </summary>
  public Task LoadPluginsAsync(
      SwitchboardConfig config,
      string configDirectory,
      CancellationToken cancellationToken = default) {
    return LoadPluginsCoreAsync(
        config,
        configDirectory,
        discoveredOverride: null,
        cancellationToken);
  }

  /// <summary>
  /// Retrieves a loaded plugin instance by case-insensitive ID.
  /// </summary>
  public bool TryGetPlugin(string pluginId, [NotNullWhen(true)] out IHotkeyPlugin? plugin) {
    if (_loadedPlugins.TryGetValue(pluginId, out LoadedPlugin? loaded)) {
      plugin = loaded.Plugin;
      return true;
    }

    plugin = null;
    return false;
  }

  /// <summary>
  /// Disposes all loaded plugins and unloads their collectible assembly load contexts.
  /// </summary>
  public async Task UnloadAllAsync() {
    if (_loadedPlugins.Count == 0) {
      return;
    }

    LoadedPlugin?[] entries = [.. _loadedPlugins.Values];
    _loadedPlugins.Clear();

    for (int i = 0; i < entries.Length; i++) {
      LoadedPlugin entry = entries[i]!;
      entries[i] = null;

      try {
        await entry.Plugin.DisposeAsync().ConfigureAwait(false);
      } catch (Exception ex) {
        Log.ErrorDisposingPlugin(_hostLogger, ex, entry.Plugin.Id);
      }

      entry.LoadContext.Unload();
    }

    CollectUnloadedContexts();
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    await UnloadAllAsync().ConfigureAwait(false);
  }

  /// <summary>
  /// Loads and initializes referenced plugins using a pre-discovered plugin map.
  /// </summary>
  internal Task LoadPluginsAsync(
      SwitchboardConfig config,
      string configDirectory,
      IReadOnlyDictionary<string, DiscoveredPlugin> discovered,
      CancellationToken cancellationToken = default) {
    ArgumentNullException.ThrowIfNull(discovered);
    return LoadPluginsCoreAsync(config, configDirectory, discovered, cancellationToken);
  }

  private async Task LoadPluginsCoreAsync(
      SwitchboardConfig config,
      string configDirectory,
      IReadOnlyDictionary<string, DiscoveredPlugin>? discoveredOverride,
      CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(config);
    ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);

    HashSet<string> neededIds = new(StringComparer.OrdinalIgnoreCase);
    foreach (BindingConfig binding in config.Bindings) {
      if (!string.IsNullOrWhiteSpace(binding.Plugin)) {
        neededIds.Add(binding.Plugin);
      }
    }

    foreach (string configuredPluginId in config.Plugins.Keys) {
      if (!string.IsNullOrWhiteSpace(configuredPluginId)) {
        neededIds.Add(configuredPluginId);
      }
    }

    if (neededIds.Count == 0) {
      return;
    }

    IReadOnlyDictionary<string, DiscoveredPlugin> discovered = discoveredOverride ??
        DiscoverPlugins(config.PluginDirectories, configDirectory, _hostLogger);

    foreach (string neededId in neededIds) {
      cancellationToken.ThrowIfCancellationRequested();

      if (_loadedPlugins.ContainsKey(neededId)) {
        continue;
      }

      if (!discovered.TryGetValue(neededId, out DiscoveredPlugin? info)) {
        Log.PluginNotFound(_hostLogger, neededId);
        continue;
      }

      LoadedPlugin? loaded = LoadPluginInstance(info);
      if (loaded is null) {
        continue;
      }

      try {
        string stateDir = XdgPaths.GetPluginStateDirectory(loaded.Plugin.Id);
        ILogger pluginLogger = _loggerFactory.CreateLogger(
            $"Switchboard.Plugin.{loaded.Plugin.Id}");
        PluginContext context = new(
            loaded.Plugin.Id,
            stateDir,
            configDirectory,
            pluginLogger);

        JsonElement? pluginConfig = config.TryGetPluginConfig(loaded.Plugin.Id, out JsonElement cfg)
            ? cfg
            : null;

        await loaded.Plugin.InitializeAsync(context, pluginConfig, cancellationToken)
            .ConfigureAwait(false);

        _loadedPlugins[loaded.Plugin.Id] = loaded;
        Log.LoadedPlugin(
            _hostLogger,
            loaded.Plugin.Id,
            loaded.Plugin.Version,
            loaded.Plugin.Name);
      } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        await DisposeFailedPluginAsync(loaded).ConfigureAwait(false);
        throw;
      } catch (Exception ex) {
        Log.FailedToInitializePlugin(_hostLogger, ex, info.Id);
        await DisposeFailedPluginAsync(loaded).ConfigureAwait(false);
      }
    }
  }

  private LoadedPlugin? LoadPluginInstance(DiscoveredPlugin info) {
    PluginLoadContext loadContext = new(info.AssemblyPath);
    try {
      Assembly assembly = loadContext.LoadFromAssemblyPath(info.AssemblyPath);
      Type? pluginType = assembly.GetType(info.TypeName, throwOnError: false);
      if (pluginType is null ||
          Activator.CreateInstance(pluginType) is not IHotkeyPlugin plugin) {
        Log.FailedToInstantiatePlugin(_hostLogger, info.TypeName, info.AssemblyPath);
        loadContext.Unload();
        return null;
      }

      return new LoadedPlugin(plugin, loadContext);
    } catch (Exception ex) {
      Log.FailedToLoadPluginAssembly(_hostLogger, ex, info.AssemblyPath);
      loadContext.Unload();
      return null;
    }
  }

  private async Task DisposeFailedPluginAsync(LoadedPlugin loaded) {
    try {
      await loaded.Plugin.DisposeAsync().ConfigureAwait(false);
    } catch (Exception ex) {
      Log.ErrorDisposingFailedPlugin(_hostLogger, ex, loaded.Plugin.Id);
    }

    loaded.LoadContext.Unload();
    CollectUnloadedContexts();
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static DiscoveredPlugin? TryInspectPluginAssembly(string dllPath, ILogger? logger) {
    PluginLoadContext loadContext = new(dllPath);
    try {
      Assembly assembly = loadContext.LoadFromAssemblyPath(dllPath);
      Type? pluginType = FindPluginType(assembly);
      if (pluginType is null) {
        return null;
      }

      var instance = (IHotkeyPlugin)Activator.CreateInstance(pluginType)!;
      if (string.IsNullOrWhiteSpace(instance.Id)) {
        return null;
      }

      return new DiscoveredPlugin(instance.Id, dllPath, pluginType.FullName!);
    } catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or
        ReflectionTypeLoadException or MissingMethodException) {
      Log.SkippingAssemblyDuringDiscovery(logger ?? NullLogger.Instance, dllPath, ex.Message);
      return null;
    } catch (Exception ex) {
      Log.UnexpectedErrorInspectingAssembly(logger ?? NullLogger.Instance, dllPath, ex.Message);
      return null;
    } finally {
      loadContext.Unload();
    }
  }

  private static Type? FindPluginType(Assembly assembly) {
    Type[] exportedTypes;
    try {
      exportedTypes = assembly.GetTypes();
    } catch (ReflectionTypeLoadException ex) {
      exportedTypes = ex.Types.Where(t => t is not null).Cast<Type>().ToArray();
    }

    Type pluginInterface = typeof(IHotkeyPlugin);
    foreach (Type type in exportedTypes) {
      if (type.IsAbstract || !type.IsPublic) {
        continue;
      }

      if (!pluginInterface.IsAssignableFrom(type)) {
        continue;
      }

      if (type.GetConstructor(Type.EmptyTypes) is null) {
        continue;
      }

      return type;
    }

    return null;
  }

  private static bool ShouldSkipAssemblyFile(string fileName) {
    return fileName.Equals("Switchboard.Abstractions.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("Switchboard.Core.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals(
            "Microsoft.Extensions.Logging.Abstractions.dll",
            StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void CollectUnloadedContexts() {
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
  }
}
