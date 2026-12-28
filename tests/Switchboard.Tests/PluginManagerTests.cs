using System.Runtime.CompilerServices;
using System.Text.Json;
using Switchboard.Abstractions;
using Switchboard.Core.Config;
using Switchboard.Core.Plugins;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class PluginManagerTests {
  [Fact]
  public async Task LoadPluginsLoadsRealPluginsSharesAbstractionsAndExcludesUnused() {
    using var temp = new TempDirectoryScope("plugin-load");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    var config = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["ts6"] = JsonDocument.Parse("""{ "port": 59999 }""").RootElement,
      },
      Bindings = [
        new BindingConfig {
          Id = "ts6-push-to-talk",
          Hotkey = "Mouse4",
          Trigger = TriggerMode.Hold,
          Plugin = "ts6",
          Action = "button",
        },
      ],
    };

    await using var manager = new PluginManager(new CapturingLoggerFactory());
    await manager.LoadPluginsAsync(config, temp.Path);

    Assert.Single(manager.LoadedPluginIds);
    Assert.True(manager.TryGetPlugin("ts6", out IHotkeyPlugin? ts6));
    Assert.False(manager.TryGetPlugin("exec", out _));
    Assert.Equal("ts6", ts6.Id);
    Assert.Equal("TeamSpeak 6 Remote Apps", ts6.Name);

    Type? iface = ts6.GetType().GetInterface(typeof(IHotkeyPlugin).FullName!);
    Assert.NotNull(iface);
    Assert.Same(typeof(IHotkeyPlugin), iface);
    Assert.Same(typeof(IHotkeyPlugin).Assembly, iface.Assembly);
    Assert.NotSame(typeof(PluginManager).Assembly, ts6.GetType().Assembly);
  }

  [Fact]
  public async Task DiscoverPluginsFollowsPrecedenceConfigDirsOverUserOverBundled() {
    using var temp = new TempDirectoryScope("plugin-precedence");
    using var env = new EnvironmentVariableScope();

    string dataHome = temp.Combine("xdg-data");
    env.Set("XDG_DATA_HOME", dataHome);

    string bundledExecDll = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "plugins", "exec", "Switchboard.Plugins.Exec.dll"));
    Assert.True(File.Exists(bundledExecDll));

    // 1. Only bundled exists in clean XDG_DATA_HOME.
    IReadOnlyDictionary<string, DiscoveredPlugin> bundledOnly =
        PluginManager.DiscoverPlugins([], temp.Path);
    Assert.True(bundledOnly.TryGetValue("exec", out DiscoveredPlugin? bundledPlugin));
    Assert.Equal(bundledExecDll, bundledPlugin.AssemblyPath);
    Assert.True(bundledOnly.ContainsKey("ts6"));

    // 2. User plugin directory overrides bundled.
    string userExecDir = Path.Combine(dataHome, "switchboard", "plugins", "exec");
    Directory.CreateDirectory(userExecDir);
    string userExecDll = Path.Combine(userExecDir, "Switchboard.Plugins.Exec.dll");
    File.Copy(bundledExecDll, userExecDll, overwrite: true);

    IReadOnlyDictionary<string, DiscoveredPlugin> userOverride =
        PluginManager.DiscoverPlugins([], temp.Path);
    Assert.True(userOverride.TryGetValue("exec", out DiscoveredPlugin? userPlugin));
    Assert.Equal(userExecDll, userPlugin.AssemblyPath);

    // 3. Config pluginDirectories overrides both user and bundled.
    string customRoot = temp.Combine("custom-plugins");
    string customExecDir = Path.Combine(customRoot, "exec");
    Directory.CreateDirectory(customExecDir);
    string customExecDll = Path.Combine(customExecDir, "Switchboard.Plugins.Exec.dll");
    File.Copy(bundledExecDll, customExecDll, overwrite: true);

    IReadOnlyDictionary<string, DiscoveredPlugin> configOverride =
        PluginManager.DiscoverPlugins(["custom-plugins"], temp.Path);
    Assert.True(configOverride.TryGetValue("exec", out DiscoveredPlugin? customPlugin));
    Assert.Equal(customExecDll, customPlugin.AssemblyPath);

    // Also verify loading both real plugins from config pluginDirectories works end-to-end.
    string bundledTs6Dll = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "plugins", "ts6", "Switchboard.Plugins.Ts6.dll"));
    string customTs6Dir = Path.Combine(customRoot, "ts6");
    Directory.CreateDirectory(customTs6Dir);
    File.Copy(bundledTs6Dll, Path.Combine(customTs6Dir, "Switchboard.Plugins.Ts6.dll"));

    env.Set("XDG_STATE_HOME", temp.Combine("xdg-state"));
    var bothConfig = new SwitchboardConfig {
      PluginDirectories = [customRoot],
      Bindings = [
        new BindingConfig {
          Id = "run-cmd",
          Hotkey = "F13",
          Plugin = "exec",
          Action = "run",
        },
        new BindingConfig {
          Id = "ptt",
          Hotkey = "Mouse4",
          Plugin = "ts6",
          Action = "button",
        },
      ],
    };

    await using var manager = new PluginManager(new CapturingLoggerFactory());
    await manager.LoadPluginsAsync(bothConfig, temp.Path);
    Assert.True(manager.TryGetPlugin("exec", out _));
    Assert.True(manager.TryGetPlugin("ts6", out _));
  }

  [Fact]
  public async Task UnloadAllAsyncUnloadsCollectibleContextAndAllowsCleanReload() {
    using var temp = new TempDirectoryScope("plugin-unload");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    var config = new SwitchboardConfig {
      Bindings = [
        new BindingConfig {
          Id = "run-cmd",
          Hotkey = "F13",
          Plugin = "exec",
          Action = "run",
        },
      ],
    };

    await using var manager = new PluginManager(new CapturingLoggerFactory());
    WeakReference weakPlugin = await LoadExecPluginWeakAsync(manager, config, temp.Path);
    Assert.True(weakPlugin.IsAlive);

    await manager.UnloadAllAsync();

    Assert.Empty(manager.LoadedPluginIds);
    Assert.False(manager.TryGetPlugin("exec", out _));

    for (int i = 0; i < 10 && weakPlugin.IsAlive; i++) {
      GC.Collect();
      GC.WaitForPendingFinalizers();
      GC.Collect();
    }

    Assert.False(weakPlugin.IsAlive);

    // Reload cycle creates a fresh active plugin instance.
    await manager.LoadPluginsAsync(config, temp.Path);
    Assert.True(manager.TryGetPlugin("exec", out IHotkeyPlugin? reloaded));
    Assert.Equal("exec", reloaded.Id);
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static async Task<WeakReference> LoadExecPluginWeakAsync(
      PluginManager manager,
      SwitchboardConfig config,
      string configDir) {
    await manager.LoadPluginsAsync(config, configDir);
    Assert.True(manager.TryGetPlugin("exec", out IHotkeyPlugin? plugin));
    return new WeakReference(plugin, trackResurrection: true);
  }
}
