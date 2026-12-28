using System.Collections.Concurrent;
using System.Threading.Channels;
using Switchboard.Abstractions;
using Switchboard.Core;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class DaemonHostTests {
  private sealed record RecordedSession(IReadOnlyList<SwallowRule> SwallowRules);

  private sealed class MockInputProvider : IInputProvider {
    private readonly Channel<(InputEvent Event, TaskCompletionSource<bool> Handled)> _events =
        Channel.CreateUnbounded<(InputEvent, TaskCompletionSource<bool>)>();
    private readonly ConcurrentQueue<RecordedSession> _sessions = new();
    private readonly SemaphoreSlim _sessionSignal = new(0);

    public List<RecordedSession> RecordedSessions => [.. _sessions];
    public int SessionCount => _sessions.Count;

    public IReadOnlyList<InputDeviceInfo> EnumerateDevices() => [];

    public async Task RunAsync(
        IReadOnlyList<SwallowRule> swallowRules,
        InputEventHandler onEvent,
        CancellationToken cancellationToken) {
      _sessions.Enqueue(new RecordedSession([.. swallowRules]));
      _sessionSignal.Release();

      while (!cancellationToken.IsCancellationRequested) {
        (InputEvent ev, TaskCompletionSource<bool> handled) =
            await _events.Reader.ReadAsync(cancellationToken);
        bool swallowed = onEvent(in ev);
        handled.TrySetResult(swallowed);
      }
    }

    public async Task WaitForSessionCountAsync(int expectedCount, TimeSpan timeout) {
      DateTime deadline = DateTime.UtcNow + timeout;
      while (_sessions.Count < expectedCount) {
        TimeSpan remaining = deadline - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero || !await _sessionSignal.WaitAsync(remaining)) {
          break;
        }
      }

      Assert.True(
          _sessions.Count >= expectedCount,
          $"Expected at least {expectedCount} sessions, got {_sessions.Count}.");
    }

    public async Task<bool> PushEventAndWaitHandledAsync(InputEvent ev, TimeSpan timeout) {
      var handled = new TaskCompletionSource<bool>(
          TaskCreationOptions.RunContinuationsAsynchronously);
      await _events.Writer.WriteAsync((ev, handled));
      return await handled.Task.WaitAsync(timeout);
    }

    public ValueTask DisposeAsync() {
      _events.Writer.TryComplete();
      _sessionSignal.Dispose();
      return ValueTask.CompletedTask;
    }
  }

  [Fact]
  public async Task RunAsyncDispatchesActionsAndReloadSafelyKeepsWorkingConfigOnInvalidUpdate() {
    using var temp = new TempDirectoryScope("daemon-host");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string configPath = temp.Combine("config.json");
    string v1File = temp.Combine("v1.txt");
    string v2File = temp.Combine("v2.txt");

    string v1Json = $$"""
      {
        "bindings": [
          {
            "id": "hold-v1",
            "hotkey": "F13",
            "trigger": "hold",
            "swallow": false,
            "plugin": "exec",
            "action": "run",
            "params": {
              "command": "/bin/sh",
              "args": ["-c", "printf '%s\\n' \"$SWITCHBOARD_PHASE\" >> \"$0\"", "{{v1File}}"],
              "phase": "both"
            }
          }
        ]
      }
      """;
    await File.WriteAllTextAsync(configPath, v1Json);

    await using var provider = new MockInputProvider();
    using var loggerFactory = new CapturingLoggerFactory();
    await using var host = new DaemonHost(provider, configPath, loggerFactory);

    using var hostCts = new CancellationTokenSource();
    Task hostTask = host.RunAsync(hostCts.Token);

    await provider.WaitForSessionCountAsync(1, TimeSpan.FromSeconds(5));
    Assert.Empty(provider.RecordedSessions[0].SwallowRules);

    // 1. Trigger v1 press and verify execution.
    bool swallowedV1 = await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Press, "dev0", "Mock Kbd", 100),
        TimeSpan.FromSeconds(5));
    Assert.False(swallowedV1);

    await WaitUntilAsync(
        () => File.Exists(v1File) &&
              File.ReadAllText(v1File).Contains("pressed", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // 2. Write INVALID config and request SIGHUP reload -> must keep active v1 session running.
    await File.WriteAllTextAsync(configPath, """
      {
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

    await WaitUntilAsync(
        () => loggerFactory.Entries.Any(
            e => e.Message.Contains("keeping active configuration", StringComparison.Ordinal)),
        TimeSpan.FromSeconds(5));
    Assert.Equal(1, provider.SessionCount);

    // Active v1 hold binding still releases cleanly on key release.
    await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F13, KeyEventType.Release, "dev0", "Mock Kbd", 200),
        TimeSpan.FromSeconds(5));
    await WaitUntilAsync(
        () => File.ReadAllText(v1File).Contains("released", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // 3. Write valid v2 config with swallow: true on F14 and reload cleanly.
    string v2Json = $$"""
      {
        "bindings": [
          {
            "id": "hold-v2",
            "hotkey": "F14",
            "trigger": "hold",
            "swallow": true,
            "plugin": "exec",
            "action": "run",
            "params": {
              "command": "/bin/sh",
              "args": ["-c", "printf '%s\\n' \"$SWITCHBOARD_PHASE\" >> \"$0\"", "{{v2File}}"],
              "phase": "both"
            }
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
              File.ReadAllText(v2File).Contains("pressed", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    await hostCts.CancelAsync();
    await hostTask;

    await WaitUntilAsync(
        () => File.ReadAllText(v2File).Contains("released", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));
  }

  [Fact]
  public async Task RequestReloadAtStartupAndSubsequentReloadApplyUpdatedConfigWithoutWedging() {
    using var temp = new TempDirectoryScope("daemon-startup-reload");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    string configPath = temp.Combine("config.json");
    string v2File = temp.Combine("v2.txt");
    string v3File = temp.Combine("v3.txt");

    string BuildConfigJson(string bindingId, string hotkey, bool swallow, string outFile) =>
        $$"""
        {
          "bindings": [
            {
              "id": "{{bindingId}}",
              "hotkey": "{{hotkey}}",
              "trigger": "press",
              "swallow": {{(swallow ? "true" : "false")}},
              "plugin": "exec",
              "action": "run",
              "params": {
                "command": "/bin/sh",
                "args": ["-c", "printf '%s\\n' \"$SWITCHBOARD_BINDING\" >> \"$0\"", "{{outFile}}"]
              }
            }
          ]
        }
        """;

    await File.WriteAllTextAsync(
        configPath,
        BuildConfigJson("v1", "F13", false, temp.Combine("v1")));

    await using var provider = new MockInputProvider();
    using var loggerFactory = new CapturingLoggerFactory();
    await using var host = new DaemonHost(provider, configPath, loggerFactory);

    using var hostCts = new CancellationTokenSource();
    Task hostTask = host.RunAsync(hostCts.Token);

    // Immediately update config and trigger reload during startup/plugin loading before RunAsync.
    await File.WriteAllTextAsync(configPath, BuildConfigJson("v2", "F14", true, v2File));
    host.RequestReload();

    await WaitUntilAsync(
        () => provider.RecordedSessions.Any(
            s => s.SwallowRules.Contains(new SwallowRule(KeyCode.F14, null))),
        TimeSpan.FromSeconds(5));

    bool swallowedV2 = await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F14, KeyEventType.Press, "dev0", "Mock Kbd", 100),
        TimeSpan.FromSeconds(5));
    Assert.True(swallowedV2);

    await WaitUntilAsync(
        () => File.Exists(v2File) &&
              File.ReadAllText(v2File).Contains("v2", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    int sessionsBeforeSecondReload = provider.SessionCount;

    // Second reload must also apply cleanly and restart the input provider session.
    await File.WriteAllTextAsync(configPath, BuildConfigJson("v3", "F15", true, v3File));
    host.RequestReload();

    await provider.WaitForSessionCountAsync(
        Math.Max(2, sessionsBeforeSecondReload + 1),
        TimeSpan.FromSeconds(5));
    Assert.True(provider.SessionCount >= 2);
    SwallowRule latestRule = Assert.Single(provider.RecordedSessions[^1].SwallowRules);
    Assert.Equal(new SwallowRule(KeyCode.F15, null), latestRule);

    bool swallowedV3 = await provider.PushEventAndWaitHandledAsync(
        new InputEvent(KeyCode.F15, KeyEventType.Press, "dev0", "Mock Kbd", 200),
        TimeSpan.FromSeconds(5));
    Assert.True(swallowedV3);

    await WaitUntilAsync(
        () => File.Exists(v3File) &&
              File.ReadAllText(v3File).Contains("v3", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    await hostCts.CancelAsync();
    await hostTask.WaitAsync(TimeSpan.FromSeconds(5));
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline) {
      if (condition()) {
        return;
      }

      await Task.Delay(20);
    }

    Assert.True(condition(), $"Condition was not met within {timeout.TotalMilliseconds} ms.");
  }
}
