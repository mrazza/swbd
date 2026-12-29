using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Core;
using Switchboard.Core.Config;
using Switchboard.Core.Plugins;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class DaemonHostTests {
  [Fact]
  public async Task RunAsyncDispatchesActionsAndReloadSafelyKeepsWorkingConfigOnInvalidUpdate() {
    using var temp = new TempDirectoryScope("daemon-host");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string pluginRoot = temp.Combine("plugins");
    string v1File = temp.Combine("v1.txt");
    string v2File = temp.Combine("v2.txt");

    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "rec1"),
        "Rec1.dll",
        new SyntheticPluginOptions {
          PluginId = "rec1",
          RecordFilePath = v1File,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "rec2"),
        "Rec2.dll",
        new SyntheticPluginOptions {
          PluginId = "rec2",
          RecordFilePath = v2File,
        });

    string configPath = temp.Combine("config.json");
    string escapedPluginRoot = pluginRoot.Replace("\\", "\\\\");

    string v1Json = $$"""
      {
        "pluginDirectories": ["{{escapedPluginRoot}}"],
        "plugins": {
          "uninstalled-warning": {}
        },
        "bindings": [
          {
            "id": "hold-v1",
            "hotkey": "F13",
            "trigger": "hold",
            "swallow": false,
            "plugin": "rec1",
            "action": "run"
          }
        ]
      }
      """;
    await File.WriteAllTextAsync(configPath, v1Json);

    await using var provider = new HermeticInputProvider();
    using var loggerFactory = new CapturingLoggerFactory();
    await using var host = new DaemonHost(provider, configPath, loggerFactory);

    using var hostCts = new CancellationTokenSource();
    Task hostTask = host.RunAsync(hostCts.Token);

    await provider.WaitForSessionCountAsync(1, TimeSpan.FromSeconds(5));
    Assert.Empty(provider.RecordedSessions[0].SwallowRules);
    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("uninstalled-warning", StringComparison.Ordinal));

    // 1. Trigger v1 press and verify hermetic plugin execution.
    bool swallowedV1 = await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Press, "dev0", "Mock Kbd", 100),
        TimeSpan.FromSeconds(5));
    Assert.False(swallowedV1);

    await WaitUntilAsync(
        () => File.Exists(v1File) &&
              File.ReadAllText(v1File).Contains("hold-v1:run:Pressed", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // 2. Write INVALID config and trigger burst reloads (tests coalescing + validation failure).
    await File.WriteAllTextAsync(configPath, """
      {
        "plugins": {
          "uninstalled-reload-warning": {}
        },
        "bindings": [
          {
            "id": "broken",
            "hotkey": "Ctrl",
            "trigger": "hold",
            "plugin": "missing",
            "action": "run"
          }
        ]
      }
      """);
    host.RequestReload();
    host.RequestReload();

    await WaitUntilAsync(
        () => loggerFactory.Entries.Any(
            e => e.Message.Contains("keeping active configuration", StringComparison.Ordinal)),
        TimeSpan.FromSeconds(5));
    Assert.Equal(1, provider.SessionCount);

    // 3. Write malformed JSON and request reload (tests FailedToLoadCandidateConfig).
    await File.WriteAllTextAsync(configPath, "{ invalid json");
    host.RequestReload();

    await WaitUntilAsync(
        () => loggerFactory.Entries.Any(
            e => e.Message.Contains(
                "Failed to load candidate configuration",
                StringComparison.Ordinal)),
        TimeSpan.FromSeconds(5));
    Assert.Equal(1, provider.SessionCount);

    // Active v1 hold binding still releases cleanly on key release.
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Release, "dev0", "Mock Kbd", 200),
        TimeSpan.FromSeconds(5));
    await WaitUntilAsync(
        () => File.ReadAllText(v1File).Contains("hold-v1:run:Released", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // 4. Write valid v2 config with swallow: true on F14 and reload cleanly.
    string v2Json = $$"""
      {
        "pluginDirectories": ["{{escapedPluginRoot}}"],
        "bindings": [
          {
            "id": "hold-v2",
            "hotkey": "F14",
            "trigger": "hold",
            "swallow": true,
            "plugin": "rec2",
            "action": "run"
          }
        ]
      }
      """;
    await File.WriteAllTextAsync(configPath, v2Json);
    host.RequestReload();

    await provider.WaitForSessionCountAsync(2, TimeSpan.FromSeconds(5));
    SwallowRule rule = Assert.Single(provider.RecordedSessions[1].SwallowRules);
    Assert.Equal(new SwallowRule(KeyCode.F14, null), rule);

    // Trigger v2 hold press (swallowed = true), then cancel daemon to verify ReleaseAllActive.
    bool swallowedV2 = await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F14, KeyEventType.Press, "dev0", "Mock Kbd", 300),
        TimeSpan.FromSeconds(5));
    Assert.True(swallowedV2);

    await WaitUntilAsync(
        () => File.Exists(v2File) &&
              File.ReadAllText(v2File).Contains("hold-v2:run:Pressed", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    await hostCts.CancelAsync();
    await hostTask;

    await WaitUntilAsync(
        () => File.ReadAllText(v2File).Contains("hold-v2:run:Released", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // Dispose twice and RequestReload after dispose are clean no-ops.
    await host.DisposeAsync();
    await host.DisposeAsync();
    host.RequestReload();
  }

  [Fact]
  public async Task RequestReloadCoversPreLoadReloadImmediateReloadAndBurstCoalescing() {
    using var temp = new TempDirectoryScope("daemon-reload-races");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string pluginRoot = temp.Combine("plugins");
    string recordFile = temp.Combine("events.txt");
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "rec"),
        "Rec.dll",
        new SyntheticPluginOptions {
          PluginId = "rec",
          RecordFilePath = recordFile,
        });

    string configPath = temp.Combine("config.json");
    string escapedPluginRoot = pluginRoot.Replace("\\", "\\\\");

    string BuildConfig(string id, string hotkey, bool swallow) => $$"""
      {
        "pluginDirectories": ["{{escapedPluginRoot}}"],
        "bindings": [
          {
            "id": "{{id}}",
            "hotkey": "{{hotkey}}",
            "trigger": "press",
            "swallow": {{(swallow ? "true" : "false")}},
            "plugin": "rec",
            "action": "ping"
          }
        ]
      }
      """;

    await File.WriteAllTextAsync(configPath, BuildConfig("v1", "F13", false));

    await using var provider = new HermeticInputProvider();
    using var loggerFactory = new CapturingLoggerFactory();
    await using var host = new DaemonHost(provider, configPath, loggerFactory);

    // 1. Trigger a pre-load reload deterministically before LoadPluginsAsync via hook.
    int preLoadHookCalls = 0;
    host._beforeSessionStartHook = async () => {
      if (Interlocked.Increment(ref preLoadHookCalls) == 1) {
        await File.WriteAllTextAsync(configPath, BuildConfig("v2", "F14", true));
        // Burst two signals so RunReloadMonitorAsync coalesces them.
        host.RequestReload();
        host.RequestReload();
        await WaitUntilAsync(
            () => loggerFactory.Entries.Any(
                e => e.Message.Contains("Reload requested", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5));
        // Give reload monitor a brief beat to publish _pendingReload before TryTakePendingReload.
        await Task.Delay(30);
      }
    };

    // 2. Trigger an immediate reload while LoadPluginsAsync is executing.
    int discoverCalls = 0;
    host._createPluginManager = lf => {
      var pm = new PluginManager(lf);
      pm._discoverPlugins = (dirs, cfgDir, log) => {
        IReadOnlyDictionary<string, DiscoveredPlugin> result =
            PluginManager.DiscoverPlugins(dirs, cfgDir, log);
        if (Interlocked.Increment(ref discoverCalls) == 1) {
          File.WriteAllText(configPath, BuildConfig("v3", "F15", true));
          host.RequestReload();
          // Wait synchronously inside discovery for reload monitor to set _pendingReload.
          DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
          while (DateTime.UtcNow < deadline &&
                 loggerFactory.Entries.Count(
                     e => e.Message.Contains("Reload requested", StringComparison.Ordinal)) < 2) {
            Thread.Sleep(5);
          }

          Thread.Sleep(30);
        }

        return result;
      };
      return pm;
    };

    using var hostCts = new CancellationTokenSource();
    Task hostTask = host.RunAsync(hostCts.Token);

    await provider.WaitForSessionCountAsync(1, TimeSpan.FromSeconds(5));
    SwallowRule activeRule = Assert.Single(provider.RecordedSessions[^1].SwallowRules);
    Assert.Equal(new SwallowRule(KeyCode.F15, null), activeRule);

    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F15, KeyEventType.Press, "dev0", "Mock Kbd", 100),
        TimeSpan.FromSeconds(5));
    await WaitUntilAsync(
        () => File.Exists(recordFile) &&
              File.ReadAllText(recordFile).Contains("v3:ping:Pressed", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    await hostCts.CancelAsync();
    await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
  }

  [Fact]
  public async Task RunAsyncHandlesValidationErrorLoadFailureNaturalExitAndPendingReloadCancel() {
    using var temp = new TempDirectoryScope("daemon-errors");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    Assert.Throws<ArgumentNullException>(() => new DaemonHost(null!));

    // 1. Invalid startup config throws InvalidOperationException and logs validation errors.
    string invalidPath = temp.Combine("invalid.json");
    await File.WriteAllTextAsync(invalidPath, """
      {
        "bindings": [
          { "id": "bad", "hotkey": "Ctrl", "plugin": "missing", "action": "" }
        ]
      }
      """);
    await using var provider1 = new HermeticInputProvider();
    using var lf1 = new CapturingLoggerFactory();
    await using var host1 = new DaemonHost(provider1, invalidPath, lf1);
    await Assert.ThrowsAsync<InvalidOperationException>(
        () => host1.RunAsync(CancellationToken.None));
    Assert.Contains(
        lf1.Entries,
        e => e.Level == LogLevel.Error && e.Message.Contains("invalid hotkey"));

    // 2. Natural exit of input provider (without cancellation or pending reload) exits cleanly.
    string validPath = temp.Combine("valid.json");
    await File.WriteAllTextAsync(validPath, """{ "bindings": [] }""");
    await using var provider2 = new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => Task.CompletedTask,
    };
    // Also tests default NullLoggerFactory when loggerFactory is omitted.
    await using var host2 = new DaemonHost(provider2, validPath);
    await host2.RunAsync(CancellationToken.None);
    Assert.Equal(1, provider2.SessionCount);

    // 3. Exception thrown during LoadPluginsAsync unloads plugins and rethrows; also tests
    //    canceling a pending reload in finally block.
    string pluginRoot = temp.Combine("plugins");
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "ok"),
        "Ok.dll",
        new SyntheticPluginOptions { PluginId = "ok" });
    string loadFailPath = temp.Combine("loadfail.json");
    await File.WriteAllTextAsync(loadFailPath, $$"""
      {
        "pluginDirectories": ["{{pluginRoot.Replace("\\", "\\\\")}}"],
        "bindings": [
          { "id": "b1", "hotkey": "F13", "plugin": "ok", "action": "run" }
        ]
      }
      """);

    await using var provider3 = new HermeticInputProvider();
    using var lf3 = new CapturingLoggerFactory();
    await using var host3 = new DaemonHost(provider3, loadFailPath, lf3);
    host3._createPluginManager = lf => {
      var pm = new PluginManager(lf);
      pm._discoverPlugins = (_, _, _) => {
        // Queue a pending reload right before failing so finally cancels _pendingReload.
        host3.RequestReload();
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline &&
               !lf3.Entries.Any(e => e.Message.Contains("Reload requested"))) {
          Thread.Sleep(5);
        }

        Thread.Sleep(30);
        throw new InvalidOperationException("simulated load failure");
      };
      return pm;
    };

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => host3.RunAsync(CancellationToken.None));
  }

  [Fact]
  public async Task RunAsyncHandlesChannelFullPriorityReleaseDropTimeoutPluginNotLoadedAndThrow() {
    using var temp = new TempDirectoryScope("daemon-dispatch-edges");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string pluginRoot = temp.Combine("plugins");
    string slowRecord = temp.Combine("slow.txt");

    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "slow"),
        "Slow.dll",
        new SyntheticPluginOptions {
          PluginId = "slow",
          RecordFilePath = slowRecord,
          ExecuteDelayMs = 250,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "failinit"),
        "FailInit.dll",
        new SyntheticPluginOptions {
          PluginId = "failinit",
          ThrowOnInit = true,
        });
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(pluginRoot, "failexec"),
        "FailExec.dll",
        new SyntheticPluginOptions {
          PluginId = "failexec",
          ThrowOnExecute = true,
        });

    string configPath = temp.Combine("config.json");
    await File.WriteAllTextAsync(configPath, $$"""
      {
        "pluginDirectories": ["{{pluginRoot.Replace("\\", "\\\\")}}"],
        "bindings": [
          { "id": "slow-hold", "hotkey": "F13", "trigger": "hold", "plugin": "slow", "action": "a" },
          { "id": "slow-press", "hotkey": "F14", "trigger": "press", "plugin": "slow", "action": "b" },
          { "id": "not-loaded", "hotkey": "F15", "trigger": "press", "plugin": "failinit", "action": "c" },
          { "id": "throws", "hotkey": "F16", "trigger": "press", "plugin": "failexec", "action": "d" }
        ]
      }
      """);

    await using var provider = new HermeticInputProvider();
    using var loggerFactory = new CapturingLoggerFactory();
    await using var host = new DaemonHost(provider, configPath, loggerFactory) {
      _dispatchChannelCapacity = 1,
      _shutdownFlushTimeout = TimeSpan.FromMilliseconds(40),
    };

    using var cts = new CancellationTokenSource();
    Task hostTask = host.RunAsync(cts.Token);
    await provider.WaitForSessionCountAsync(1, TimeSpan.FromSeconds(5));

    // Fire not-loaded plugin binding and throwing plugin binding first.
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F15, KeyEventType.Press, "dev0", "Mock", 10),
        TimeSpan.FromSeconds(5));
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F16, KeyEventType.Press, "dev0", "Mock", 20),
        TimeSpan.FromSeconds(5));

    await WaitUntilAsync(
        () => loggerFactory.Entries.Any(e => e.Message.Contains("is not loaded")) &&
              loggerFactory.Entries.Any(e => e.Message.Contains("threw an exception")),
        TimeSpan.FromSeconds(5));

    // Saturate capacity=1 channel:
    // 1st press is picked up by worker (blocks 250ms),
    // 2nd press fills the 1-slot channel,
    // 3rd press overflows and gets dropped (DispatchChannelFullDroppedAction),
    // release of F13 overflows and gets queued on priorityReleaseQueue!
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Press, "dev0", "Mock", 30),
        TimeSpan.FromSeconds(5));
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F14, KeyEventType.Press, "dev0", "Mock", 40),
        TimeSpan.FromSeconds(5));
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F14, KeyEventType.Press, "dev0", "Mock", 50),
        TimeSpan.FromSeconds(5));
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Release, "dev0", "Mock", 60),
        TimeSpan.FromSeconds(5));

    await WaitUntilAsync(
        () => loggerFactory.Entries.Any(e => e.Message.Contains("dropped Pressed action")) &&
              loggerFactory.Entries.Any(e => e.Message.Contains("priority queue")),
        TimeSpan.FromSeconds(5));

    // Wait for the priority release to drain AND finish its 250ms ExecuteAsync delay cleanly.
    await WaitUntilAsync(
        () => File.Exists(slowRecord) &&
              File.ReadAllText(slowRecord).Contains("slow-hold:a:Released"),
        TimeSpan.FromSeconds(5));
    await Task.Delay(350);

    // Now start another slow hold press and immediately cancel so shutdown flush times out
    // (40ms < 250ms), covering TimedOutFlushingPluginActions AND dropped release on completed channel.
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Press, "dev0", "Mock", 70),
        TimeSpan.FromSeconds(5));
    await cts.CancelAsync();
    await hostTask.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Contains(
        loggerFactory.Entries,
        e => e.Message.Contains("Timed out waiting for pending plugin actions"));
  }

  [Fact]
  public async Task RunAsyncAlreadyCanceledTokenSkipsLoopCleanly() {
    using var temp = new TempDirectoryScope("daemon-precanceled");
    string configPath = temp.Combine("config.json");
    await File.WriteAllTextAsync(configPath, """{ "bindings": [] }""");

    await using var provider = new HermeticInputProvider();
    await using var host = new DaemonHost(provider, configPath);

    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    await host.RunAsync(cts.Token);
    Assert.Equal(0, provider.SessionCount);
  }

  [Fact]
  public void CoreLogMessagesCoverEnabledAndDisabledLoggerBranches() {
    ILogger[] loggers = [new CapturingLogger(), NullLogger.Instance];
    var ex = new InvalidOperationException("test");
    var ver = new Version(1, 0, 0);

    foreach (ILogger logger in loggers) {
      Log.ReloadingConfigAndPlugins(logger);
      Log.DispatchChannelFullQueuedRelease(logger, "b1");
      Log.DispatchChannelFullDroppedAction(logger, TriggerPhase.Pressed, "b1");
      Log.SwitchboardActive(logger, 1, 1);
      Log.TimedOutFlushingPluginActions(logger);
      Log.LoadingConfig(logger, "/tmp/c.json");
      Log.ConfigValidationWarning(logger, "warn");
      Log.ConfigValidationError(logger, "err");
      Log.ReloadRequestedValidating(logger, "/tmp/c.json");
      Log.ReloadValidationError(logger, "err");
      Log.ReloadAborted(logger);
      Log.FailedToLoadCandidateConfig(logger, ex);
      Log.PluginNotLoaded(logger, "p", "b");
      Log.PluginExecutionFailed(logger, ex, "p", "a", "b");
      Log.FailedToEnumeratePluginDir(logger, "/d", "m");
      Log.FailedToEnumerateAssemblies(logger, "/d", "m");
      Log.PluginOverride(logger, "p", "/a", "/b");
      Log.PluginNotFound(logger, "p");
      Log.LoadedPlugin(logger, "p", ver, "name");
      Log.FailedToInitializePlugin(logger, ex, "p");
      Log.ErrorDisposingPlugin(logger, ex, "p");
      Log.FailedToInstantiatePlugin(logger, "T", "/a");
      Log.FailedToLoadPluginAssembly(logger, ex, "/a");
      Log.ErrorDisposingFailedPlugin(logger, ex, "p");
      Log.SkippingAssemblyDuringDiscovery(logger, "/a", "m");
      Log.UnexpectedErrorInspectingAssembly(logger, "/a", "m");
    }

    Assert.NotEmpty(((CapturingLogger)loggers[0]).Entries);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline) {
      if (condition()) {
        return;
      }

      await Task.Delay(15);
    }

    Assert.True(condition(), $"Condition was not met within {timeout.TotalMilliseconds} ms.");
  }
}
