using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using Switchboard.Abstractions;
using Switchboard.Core.Config;
using Switchboard.Core.Plugins;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class PluginManagerTests {
  [Fact]
  public async Task LoadPluginsLoadsRealExecPluginSharesAbstractionsAndExcludesUnused() {
    using var temp = new TempDirectoryScope("plugin-load");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    var config = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["exec"] = JsonElement.Parse("""{ "defaultShell": "/nonexistent" }"""),
      },
      Bindings = [
        new BindingConfig {
          Id = "run-cmd",
          Hotkey = "F13",
          Trigger = TriggerMode.Press,
          Plugin = "exec",
          Action = "run",
        },
      ],
    };

    await using var manager = new PluginManager(new CapturingLoggerFactory());
    await manager.LoadPluginsAsync(config, temp.Path);

    Assert.Single(manager.LoadedPluginIds);
    Assert.True(manager.TryGetPlugin("exec", out IHotkeyPlugin? exec));
    Assert.False(manager.TryGetPlugin("ts6", out _));
    Assert.Equal("exec", exec.Id);
    Assert.Equal("Command Execution", exec.Name);

    Type? iface = exec.GetType().GetInterface(typeof(IHotkeyPlugin).FullName!);
    Assert.NotNull(iface);
    Assert.Same(typeof(IHotkeyPlugin), iface);
    Assert.Same(typeof(IHotkeyPlugin).Assembly, iface.Assembly);
    Assert.NotSame(typeof(PluginManager).Assembly, exec.GetType().Assembly);

    // Loading again skips already-loaded plugins cleanly.
    await manager.LoadPluginsAsync(config, temp.Path);
    Assert.Single(manager.LoadedPluginIds);
  }

  [Fact]
  public async Task DiscoverPluginsFollowsPrecedenceConfigDirsOverUserOverBundled() {
    using var temp = new TempDirectoryScope("plugin-precedence");
    using var env = new EnvironmentVariableScope();

    string dataHome = temp.Combine("xdg-data");
    env.Set("XDG_DATA_HOME", dataHome);
    env.Set("XDG_STATE_HOME", temp.Combine("xdg-state"));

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

    var logger = new CapturingLogger();
    IReadOnlyDictionary<string, DiscoveredPlugin> userOverride =
        PluginManager.DiscoverPlugins(["   "], temp.Path, logger);
    Assert.True(userOverride.TryGetValue("exec", out DiscoveredPlugin? userPlugin));
    Assert.Equal(userExecDll, userPlugin.AssemblyPath);
    Assert.Contains(logger.Entries, e => e.Message.Contains("overrides", StringComparison.Ordinal));

    // 3. Config pluginDirectories overrides both user and bundled (relative & rooted).
    string customRoot = temp.Combine("custom-plugins");
    string customExecDir = Path.Combine(customRoot, "exec");
    Directory.CreateDirectory(customExecDir);
    string customExecDll = Path.Combine(customExecDir, "Switchboard.Plugins.Exec.dll");
    File.Copy(bundledExecDll, customExecDll, overwrite: true);

    IReadOnlyDictionary<string, DiscoveredPlugin> configOverride =
        PluginManager.DiscoverPlugins(["custom-plugins"], temp.Path);
    Assert.True(configOverride.TryGetValue("exec", out DiscoveredPlugin? customPlugin));
    Assert.Equal(customExecDll, customPlugin.AssemblyPath);

    // Also test synthetic plugin discovery + loading alongside exec without network I/O.
    string customSynthDir = Path.Combine(customRoot, "synth");
    SyntheticPluginEmitter.EmitPluginDll(
        customSynthDir,
        "Synth.dll",
        new SyntheticPluginOptions {
          PluginId = "synth",
          PluginName = "Synthetic Companion",
        });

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
          Id = "run-synth",
          Hotkey = "F14",
          Plugin = "synth",
          Action = "ping",
        },
      ],
    };

    IReadOnlySet<string> ids = PluginManager.DiscoverAvailablePluginIds(bothConfig, temp.Path);
    Assert.Contains("exec", ids);
    Assert.Contains("synth", ids);

    // Calling DiscoverPlugins with null configDirectory exercises relative path resolution.
    IReadOnlyDictionary<string, DiscoveredPlugin> nullConfigDir =
        PluginManager.DiscoverPlugins(["nonexistent-relative-dir"], null);
    Assert.NotNull(nullConfigDir);

    await using var manager = new PluginManager();
    await manager.LoadPluginsAsync(bothConfig, temp.Path);
    Assert.True(manager.TryGetPlugin("exec", out _));
    Assert.True(manager.TryGetPlugin("synth", out _));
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
    // UnloadAllAsync when empty is a clean no-op.
    await manager.UnloadAllAsync();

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

  [Fact]
  public void DiscoverPluginsHandlesSkippedFilesBadAssembliesReflectionErrorsAndIoFailures() {
    using var temp = new TempDirectoryScope("plugin-discovery-edges");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string pluginRoot = temp.Combine("plugins");

    // 1. Subdir with skipped host/resource DLL names + corrupt DLL + plain DLL + empty-ID plugin.
    string miscDir = Path.Combine(pluginRoot, "01-misc");
    Directory.CreateDirectory(miscDir);
    File.WriteAllText(Path.Combine(miscDir, "Switchboard.Abstractions.dll"), "skip");
    File.WriteAllText(Path.Combine(miscDir, "Switchboard.Core.dll"), "skip");
    File.WriteAllText(
        Path.Combine(miscDir, "Microsoft.Extensions.Logging.Abstractions.dll"),
        "skip");
    File.WriteAllText(Path.Combine(miscDir, "Example.resources.dll"), "skip");
    File.WriteAllBytes(Path.Combine(miscDir, "Corrupt.dll"), [0x00, 0x01, 0x02, 0x03]);
    SyntheticPluginEmitter.EmitPlainLibraryDll(miscDir, "NoPluginsHere");
    SyntheticPluginEmitter.EmitPluginDll(
        miscDir,
        "EmptyId.dll",
        new SyntheticPluginOptions { PluginId = "   " });

    // 2. Subdir with throwing constructor (hits UnexpectedErrorInspectingAssembly).
    string throwDir = Path.Combine(pluginRoot, "02-throw");
    SyntheticPluginEmitter.EmitPluginDll(
        throwDir,
        "ThrowingCtor.dll",
        new SyntheticPluginOptions {
          PluginId = "throwing",
          ThrowOnCtor = true,
        });

    // 3. Subdir with abstract, nested, non-plugin, and non-default-ctor types before valid plugin.
    string mixedDir = Path.Combine(pluginRoot, "03-mixed");
    SyntheticPluginEmitter.EmitPluginDll(
        mixedDir,
        "MixedTypes.dll",
        new SyntheticPluginOptions {
          PluginId = "mixed-ok",
          IncludeNonPluginTypes = true,
        });

    // 4. Subdir with assembly referencing a deleted dependency (ReflectionTypeLoadException).
    string tempDepDir = temp.Combine("temp-dep");
    string depDll = SyntheticPluginEmitter.EmitPlainLibraryDll(
        tempDepDir,
        "MissingDepLib",
        "MissingBase");
    string partialDir = Path.Combine(pluginRoot, "04-partial");
    SyntheticPluginEmitter.EmitPluginWithMissingReferenceDll(
        partialDir,
        "PartialTypes.dll",
        depDll,
        "partial-ok");
    File.Delete(depDll);

    var logger = new CapturingLogger();
    IReadOnlyDictionary<string, DiscoveredPlugin> found =
        PluginManager.DiscoverPlugins([pluginRoot], temp.Path, logger);

    Assert.True(found.ContainsKey("mixed-ok"));
    Assert.True(found.ContainsKey("partial-ok"));
    Assert.False(found.ContainsKey("throwing"));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Skipping", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Unexpected error inspecting", StringComparison.Ordinal));

    // Also run with null logger to cover null-coalescing logger fallbacks.
    IReadOnlyDictionary<string, DiscoveredPlugin> foundNoLogger =
        PluginManager.DiscoverPlugins([pluginRoot], temp.Path, null);
    Assert.True(foundNoLogger.ContainsKey("mixed-ok"));

    // 5. Exercise Directory.GetDirectories and Directory.GetFiles permission errors via chmod 000.
    if (OperatingSystem.IsLinux() && !IsRunningAsRoot()) {
      string failRoot = temp.Combine("fail-root");
      string failSub = Path.Combine(failRoot, "sub");
      Directory.CreateDirectory(failSub);
      const UnixFileMode rwUserDir =
          UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

      File.SetUnixFileMode(failRoot, UnixFileMode.None);
      try {
        PluginManager.DiscoverPlugins([failRoot], temp.Path, logger);
        PluginManager.DiscoverPlugins([failRoot], temp.Path, null);
      } finally {
        File.SetUnixFileMode(failRoot, rwUserDir);
      }

      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains(
              "Failed to enumerate plugin directory",
              StringComparison.Ordinal));

      File.SetUnixFileMode(failSub, UnixFileMode.None);
      try {
        PluginManager.DiscoverPlugins([failRoot], temp.Path, logger);
        PluginManager.DiscoverPlugins([failRoot], temp.Path, null);
      } finally {
        File.SetUnixFileMode(failSub, rwUserDir);
      }

      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("Failed to enumerate assemblies", StringComparison.Ordinal));
    }

    Assert.Throws<ArgumentNullException>(() => PluginManager.DiscoverPlugins(null!));
    Assert.Throws<ArgumentNullException>(() => PluginManager.DiscoverAvailablePluginIds(null!));
  }

  [Fact]
  public async Task LoadPluginsAsyncHandlesEmptyMissingInstantiationInitCancelAndDisposeErrors() {
    using var temp = new TempDirectoryScope("plugin-load-errors");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    var loggerFactory = new CapturingLoggerFactory();
    await using var manager = new PluginManager(loggerFactory);

    await Assert.ThrowsAsync<ArgumentNullException>(
        () => manager.LoadPluginsAsync(null!, temp.Path));
    await Assert.ThrowsAsync<ArgumentException>(
        () => manager.LoadPluginsAsync(new SwitchboardConfig(), "   "));

    // Empty neededIds (including whitespace plugin IDs in bindings and Plugins dict).
    var emptyConfig = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["  "] = JsonElement.Parse("{}"),
      },
      Bindings = [
        new BindingConfig { Id = "b1", Hotkey = "F13", Plugin = " ", Action = "run" },
      ],
    };
    await manager.LoadPluginsAsync(emptyConfig, temp.Path);
    Assert.Empty(manager.LoadedPluginIds);

    // Emit synthetic assemblies for every failure mode.
    string root = temp.Combine("custom");
    string plainDll = SyntheticPluginEmitter.EmitPlainLibraryDll(
        Path.Combine(root, "plain"),
        "PlainOnly",
        "PlainHelper");
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(root, "initfail"),
        "InitFail.dll",
        new SyntheticPluginOptions { PluginId = "init-fail", ThrowOnInit = true });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(root, "initfail2"),
        "InitFail2.dll",
        new SyntheticPluginOptions {
          PluginId = "init-fail-dispose-fail",
          ThrowOnInit = true,
          ThrowOnDispose = true,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(root, "initoce"),
        "InitOce.dll",
        new SyntheticPluginOptions {
          PluginId = "init-oce",
          ThrowOperationCanceledOnInit = true,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(root, "disposefail"),
        "DisposeFail.dll",
        new SyntheticPluginOptions {
          PluginId = "dispose-fail",
          ThrowOnDispose = true,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(root, "cancelwait"),
        "CancelWait.dll",
        new SyntheticPluginOptions {
          PluginId = "cancel-wait",
          WaitForCancellationOnInit = true,
        });

    // Discover and load real synthetic plugins for not-found, init failure, dispose failure,
    // and uncanceled OperationCanceledException.
    var discoveredErrorConfig = new SwitchboardConfig {
      PluginDirectories = [root],
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["dispose-fail"] = JsonElement.Parse("{}"),
      },
      Bindings = [
        new BindingConfig { Id = "b0", Hotkey = "F13", Plugin = "not-found", Action = "x" },
        new BindingConfig { Id = "b4", Hotkey = "F17", Plugin = "init-fail", Action = "x" },
        new BindingConfig {
          Id = "b5",
          Hotkey = "F18",
          Plugin = "init-fail-dispose-fail",
          Action = "x",
        },
        new BindingConfig { Id = "b6", Hotkey = "F19", Plugin = "init-oce", Action = "x" },
      ],
    };

    await manager.LoadPluginsAsync(discoveredErrorConfig, temp.Path);

    // Exercise the 3 TOCTOU LoadPluginInstance error paths via the internal overload.
    string corruptDll = temp.Combine("corrupt-load.dll");
    await File.WriteAllBytesAsync(corruptDll, [0x00, 0x01, 0x02, 0x03]);
    Dictionary<string, DiscoveredPlugin> toctouDiscovered = new(StringComparer.OrdinalIgnoreCase) {
      ["bad-type-name"] = new("bad-type-name", plainDll, "DoesNotExistType"),
      ["not-a-plugin"] = new("not-a-plugin", plainDll, "PlainHelper"),
      ["missing-file"] = new("missing-file", corruptDll, "Any"),
    };
    var toctouConfig = new SwitchboardConfig {
      Bindings = [
        new BindingConfig { Id = "b1", Hotkey = "F14", Plugin = "bad-type-name", Action = "x" },
        new BindingConfig { Id = "b2", Hotkey = "F15", Plugin = "not-a-plugin", Action = "x" },
        new BindingConfig { Id = "b3", Hotkey = "F16", Plugin = "missing-file", Action = "x" },
      ],
    };

    await Assert.ThrowsAsync<ArgumentNullException>(
        () => manager.LoadPluginsAsync(toctouConfig, temp.Path, discovered: null!));
    await manager.LoadPluginsAsync(toctouConfig, temp.Path, toctouDiscovered);

    Assert.True(manager.TryGetPlugin("dispose-fail", out _));
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("was not found", StringComparison.Ordinal));
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Failed to instantiate", StringComparison.Ordinal));
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Failed to load plugin assembly", StringComparison.Ordinal));
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Failed to initialize plugin", StringComparison.Ordinal));
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Error disposing failed plugin", StringComparison.Ordinal));

    // Unload logs error when DisposeAsync throws.
    await manager.UnloadAllAsync();
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Error disposing plugin", StringComparison.Ordinal));

    // Cancellation during InitializeAsync disposes failed plugin and rethrows.
    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
    var cancelConfig = new SwitchboardConfig {
      PluginDirectories = [root],
      Bindings = [
        new BindingConfig { Id = "c1", Hotkey = "F13", Plugin = "cancel-wait", Action = "x" },
      ],
    };
    await Assert.ThrowsAnyAsync<OperationCanceledException>(
        () => manager.LoadPluginsAsync(cancelConfig, temp.Path, cts.Token));
  }

  [Fact]
  public void PluginLoadContextResolvesManagedAndUnmanagedDependencies() {
    Assert.Throws<ArgumentException>(() => new PluginLoadContext(" "));

    using var temp = new TempDirectoryScope("plugin-alc");
    string dir = temp.Combine("pkg");
    string mainDll = SyntheticPluginEmitter.EmitPlainLibraryDll(dir, "MainPlugin", "MainType");
    SyntheticPluginEmitter.EmitPlainLibraryDll(dir, "PrivateDep", "DepType");
    string fakeNative = Path.Combine(dir, "libfakenative.so");
    File.WriteAllBytes(fakeNative, [0x01, 0x02, 0x03, 0x04]);

    string depsJson = """
      {
        "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0" },
        "targets": {
          ".NETCoreApp,Version=v10.0": {
            "MainPlugin/1.0.0": {
              "runtime": { "MainPlugin.dll": {} },
              "dependencies": { "PrivateDep": "1.0.0" }
            },
            "PrivateDep/1.0.0": {
              "runtime": { "PrivateDep.dll": {} },
              "native": { "libfakenative.so": {} }
            }
          }
        },
        "libraries": {
          "MainPlugin/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
          "PrivateDep/1.0.0": { "type": "project", "serviceable": false, "sha512": "" }
        }
      }
      """;
    File.WriteAllText(Path.Combine(dir, "MainPlugin.deps.json"), depsJson);

    var ctx = new PluginLoadContext(mainDll);
    try {
      Assembly loadedMainAsm = ctx.LoadFromAssemblyPath(mainDll);

      // Shared host assembly falls back to the default ALC.
      Assembly shared = ctx.LoadFromAssemblyName(typeof(IHotkeyPlugin).Assembly.GetName());
      Assert.Same(typeof(IHotkeyPlugin).Assembly, shared);

      // Unknown assembly throws FileNotFoundException after Load returns null.
      Assert.Throws<FileNotFoundException>(
          () => ctx.LoadFromAssemblyName(new AssemblyName("DoesNotExistAssembly")));

      // Private dependency in deps.json resolves and loads into collectible context.
      Assembly dep = ctx.LoadFromAssemblyName(new AssemblyName("PrivateDep"));
      Assert.Equal("PrivateDep", dep.GetName().Name);
      Assert.Same(ctx, AssemblyLoadContext.GetLoadContext(dep));

      // Unknown unmanaged library returns false after LoadUnmanagedDll returns nint.Zero.
      Assert.False(NativeLibrary.TryLoad("nonexistent_native_lib", loadedMainAsm, null, out _));

      // Known unmanaged library in deps.json resolves path and invokes LoadUnmanagedDllFromPath
      // (which throws because our dummy bytes are not a valid ELF shared library).
      Assert.Throws<DllNotFoundException>(
          () => NativeLibrary.TryLoad("fakenative", loadedMainAsm, null, out _));
    } finally {
      ctx.Unload();
    }
  }

  private static bool IsRunningAsRoot() {
    if (!OperatingSystem.IsLinux()) {
      return false;
    }

    foreach (string line in File.ReadLines("/proc/self/status")) {
      if (line.StartsWith("Uid:", StringComparison.Ordinal)) {
        string[] parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 2 && parts[2] == "0";
      }
    }

    return false;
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
