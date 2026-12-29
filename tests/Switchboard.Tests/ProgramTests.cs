using System.CommandLine;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Daemon;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class ProgramTests {
  private const int _sighup = 1;
  private const nint _sigDfl = 0;
  private const nint _sigErr = -1;

  [Fact]
  public async Task MainInvokesVersionCleanly() {
    using var outWriter = new StringWriter();
    TextWriter originalOut = Console.Out;
    Console.SetOut(outWriter);
    try {
      int exitCode = await Program.Main(["--version"]);
      Assert.Equal(0, exitCode);
    } finally {
      Console.SetOut(originalOut);
    }

    Assert.False(string.IsNullOrWhiteSpace(outWriter.ToString()));
  }

  [Fact]
  public async Task DevicesCommandPrintsEmptyAndAllDevicePermissionCategories() {
    using var outWriter = new StringWriter();
    InvocationConfiguration invocationConfig = CreateInvocationConfig(outWriter, TextWriter.Null);

    var provider = new HermeticInputProvider();
    RootCommand root = Program.BuildRootCommand((_, _) => provider);

    // 1. No devices.
    int emptyExit = await root.Parse(["devices"]).InvokeAsync(invocationConfig);
    Assert.Equal(0, emptyExit);
    Assert.Contains("No /dev/input/event* input devices found.", outWriter.ToString());

    // 2. Accessible, inaccessible-keyboard, inaccessible-mouse, inaccessible-neither.
    outWriter.GetStringBuilder().Clear();
    IReadOnlySet<KeyCode> keys = new HashSet<KeyCode>([KeyCode.A, KeyCode.B]);
    provider.Devices = [
      new InputDeviceInfo("/dev/input/event0", "Kbd", "/dev/input/event0", true, false, keys, true),
      new InputDeviceInfo(
          "/dev/input/event1",
          "LockedKbd",
          "/dev/input/event1",
          true,
          false,
          keys,
          false),
      new InputDeviceInfo(
          "/dev/input/event2",
          "LockedMouse",
          "/dev/input/event2",
          false,
          true,
          keys,
          false),
      new InputDeviceInfo(
          "/dev/input/event3",
          "LockedOther",
          "/dev/input/event3",
          false,
          false,
          keys,
          false),
    ];

    int listExit = await root.Parse(["devices"]).InvokeAsync(invocationConfig);
    Assert.Equal(0, listExit);
    string output = outWriter.ToString();
    Assert.Contains("\"Kbd\"  [keyboard=True, mouse=False, keys=2]", output);
    Assert.Contains(
        "\"LockedKbd\"  [keyboard=True, mouse=False, keys=2, permission denied]",
        output);
    Assert.Contains(
        "\"LockedMouse\"  [keyboard=False, mouse=True, keys=2, permission denied]",
        output);
    Assert.Contains("\"LockedOther\"  [permission denied]", output);
  }

  [Fact]
  public async Task ValidateCommandCoversLoadFailureValidWithWarningsAndInvalidConfig() {
    using var temp = new TempDirectoryScope("program-validate");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    using var outWriter = new StringWriter();
    using var errWriter = new StringWriter();
    InvocationConfiguration invocationConfig = CreateInvocationConfig(outWriter, errWriter);
    RootCommand root = Program.BuildRootCommand();

    // 1. Missing file -> load failure (exit 1).
    int missingExit = await root.Parse(["validate", "--config", temp.Combine("missing.json")])
        .InvokeAsync(invocationConfig);
    Assert.Equal(1, missingExit);
    Assert.Contains("Error loading configuration", errWriter.ToString());

    // 2. Valid config with a plugin warning -> exit 0, warning on stderr, valid summary on stdout.
    outWriter.GetStringBuilder().Clear();
    errWriter.GetStringBuilder().Clear();
    string validWarnPath = temp.Combine("valid-warn.json");
    await File.WriteAllTextAsync(validWarnPath, """
      {
        "plugins": { "uninstalled": {} },
        "bindings": [
          { "id": "b1", "hotkey": "F13", "trigger": "press", "plugin": "exec", "action": "run" }
        ]
      }
      """);

    int validExit = await root.Parse(["validate", "-c", validWarnPath])
        .InvokeAsync(invocationConfig);
    Assert.Equal(0, validExit);
    Assert.Contains("Warning:", errWriter.ToString());
    Assert.Contains("is valid (1 binding(s)", outWriter.ToString());

    // 3. Invalid config -> exit 1, errors on stderr.
    outWriter.GetStringBuilder().Clear();
    errWriter.GetStringBuilder().Clear();
    string invalidPath = temp.Combine("invalid.json");
    await File.WriteAllTextAsync(invalidPath, """
      {
        "bindings": [
          { "id": "bad", "hotkey": "Ctrl", "plugin": "missing", "action": "" }
        ]
      }
      """);

    int invalidExit = await root.Parse(["validate", "-c", invalidPath])
        .InvokeAsync(invocationConfig);
    Assert.Equal(1, invalidExit);
    Assert.Contains("Error:", errWriter.ToString());
    Assert.Contains("is invalid", errWriter.ToString());
  }

  [Fact]
  public async Task InspectCommandHandlesEventsFilteringUnknownKeyCancellationAndFailure() {
    using var outWriter = new StringWriter();
    using var errWriter = new StringWriter();
    InvocationConfiguration invocationConfig = CreateInvocationConfig(outWriter, errWriter);

    // 1. No filter: emits Press, skips Repeat, prints Release, prints UNKNOWN for KeyCode.None.
    var provider1 = new HermeticInputProvider {
      CustomRunAsync = EmitUnfilteredInspectEventsAsync,
    };
    RootCommand root1 = Program.BuildRootCommand((_, _) => provider1);

    int exit1 = await root1.Parse(["inspect"]).InvokeAsync(invocationConfig);
    Assert.Equal(0, exit1);
    string output1 = outWriter.ToString();
    Assert.Contains("Inspecting input events (Ctrl+C to stop)...", output1);
    Assert.Contains("KEY_A", output1);
    Assert.Contains("UNKNOWN", output1);
    Assert.DoesNotContain("Repeat", output1);

    // 2. With filter: matches by DeviceId, matches by DeviceName substring, skips non-matching.
    outWriter.GetStringBuilder().Clear();
    var provider2 = new HermeticInputProvider {
      CustomRunAsync = EmitFilteredInspectEventsAsync,
    };
    RootCommand root2 = Program.BuildRootCommand((_, _) => provider2);

    int exit2 = await root2.Parse(["inspect", "--device", "matchfilter"])
        .InvokeAsync(invocationConfig);
    Assert.Equal(0, exit2);
    string output2 = outWriter.ToString();
    Assert.Contains("matching 'matchfilter'", output2);
    Assert.Contains("KEY_F13", output2);
    Assert.Contains("KEY_F14", output2);
    Assert.DoesNotContain("KEY_F15", output2);

    // 3. Cancellation returns 0.
    using var cancelCts = new CancellationTokenSource();
    var provider3 = new HermeticInputProvider {
      CustomRunAsync = (_, _, ct) => {
        cancelCts.Cancel();
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
      },
    };
    RootCommand root3 = Program.BuildRootCommand((_, _) => provider3);
    int exit3 = await root3.Parse(["inspect"])
        .InvokeAsync(invocationConfig, cancelCts.Token);
    Assert.Equal(0, exit3);

    // 4. Uncanceled OperationCanceledException returns 1 and logs InspectFailed.
    var provider4 = new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => throw new OperationCanceledException("spurious"),
    };
    RootCommand root4 = Program.BuildRootCommand((_, _) => provider4);
    int exit4 = await root4.Parse(["inspect"]).InvokeAsync(invocationConfig);
    Assert.Equal(1, exit4);
  }

  [Fact]
  public async Task RunCommandCoversSuccessCancellationFailureAndRealPosixSighup() {
    using var temp = new TempDirectoryScope("program-run");
    using var env = new EnvironmentVariableScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    InvocationConfiguration invocationConfig = CreateInvocationConfig(
        TextWriter.Null,
        TextWriter.Null);

    string validConfig = temp.Combine("config.json");
    await File.WriteAllTextAsync(validConfig, """{ "bindings": [] }""");

    // 1. `run` subcommand delivers a real POSIX SIGHUP to this process, verifying that
    //    PosixSignalRegistration cancels termination and reloads DaemonHost into session 2.
    var sighupDelivered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    int sessionIndex = 0;
    var providerForReload = new HermeticInputProvider {
      CustomRunAsync = (_, _, ct) => DeliverRealSighupOnFirstSessionAsync(
          () => Interlocked.Increment(ref sessionIndex),
          sighupDelivered,
          ct),
    };
    RootCommand rootReload = Program.BuildRootCommand((_, _) => providerForReload);

    nint previousHandler = PosixSignalHandler(_sighup, _sigDfl);
    try {
      int exitRun = await rootReload
          .Parse(["run", "--config", validConfig, "--log-level", "warning"])
          .InvokeAsync(invocationConfig);
      Assert.Equal(0, exitRun);
    } finally {
      if (previousHandler != _sigErr) {
        _ = PosixSignalHandler(_sighup, previousHandler);
      }
    }

    Assert.True(sighupDelivered.Task.IsCompletedSuccessfully);
    Assert.Equal(2, sessionIndex);

    // 2. `run` subcommand canceled during plugin initialization throws
    //    OperationCanceledException from DaemonHost.RunAsync -> RunDaemonAsync returns 0.
    string cancelPluginRoot = temp.Combine("cancel-plugins");
    SyntheticPluginEmitter.EmitPluginDll(
        Path.Combine(cancelPluginRoot, "waitinit"),
        "WaitInit.dll",
        new SyntheticPluginOptions {
          PluginId = "waitinit",
          WaitForCancellationOnInit = true,
        });
    string cancelConfigPath = temp.Combine("cancel-config.json");
    await File.WriteAllTextAsync(cancelConfigPath, $$"""
      {
        "pluginDirectories": ["{{cancelPluginRoot.Replace("\\", "\\\\")}}"],
        "bindings": [
          { "id": "c1", "hotkey": "F13", "plugin": "waitinit", "action": "x" }
        ]
      }
      """);

    using var runCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
    RootCommand rootCancel = Program.BuildRootCommand((_, _) => new HermeticInputProvider());
    int exitCancel = await rootCancel.Parse(["run", "-c", cancelConfigPath])
        .InvokeAsync(invocationConfig, runCts.Token);
    Assert.Equal(0, exitCancel);

    // 3. `run` subcommand with invalid config returns 1 and logs DaemonFailed.
    RootCommand rootFail = Program.BuildRootCommand((_, _) => new HermeticInputProvider());
    int exitFail = await rootFail
        .Parse(["run", "-c", temp.Combine("does-not-exist.json")])
        .InvokeAsync(invocationConfig);
    Assert.Equal(1, exitFail);

    // 4. `run` subcommand where provider throws uncanceled OperationCanceledException -> returns 1.
    var providerOce = new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => throw new OperationCanceledException("spurious"),
    };
    RootCommand rootOce = Program.BuildRootCommand((_, _) => providerOce);
    int exitOce = await rootOce.Parse(["run", "-c", validConfig]).InvokeAsync(invocationConfig);
    Assert.Equal(1, exitOce);
  }

  [Fact]
  public async Task DefaultInputProviderFactoryCreatesLinuxProviderWithoutDeviceIo() {
    using ILoggerFactory lf = NullLoggerFactory.Instance;
    await using IInputProvider swbdProvider = Program.CreateDefaultInputProvider(lf, "swbd");
    await using IInputProvider inspectProvider = Program.CreateDefaultInputProvider(lf, "inspect");

    Assert.NotNull(swbdProvider);
    Assert.NotNull(inspectProvider);
  }

  [Fact]
  public void DaemonLogMessagesCoverEnabledAndDisabledLoggerBranches() {
    ILogger[] loggers = [new CapturingLogger(), NullLogger.Instance];
    var ex = new InvalidOperationException("daemon-err");

    foreach (ILogger logger in loggers) {
      Log.DaemonFailed(logger, ex, ex.Message);
      Log.InspectFailed(logger, ex, ex.Message);
    }

    Assert.Equal(2, ((CapturingLogger)loggers[0]).Entries.Count);
  }

  private static InvocationConfiguration CreateInvocationConfig(
      TextWriter output,
      TextWriter error) {
    return new InvocationConfiguration {
      Output = output,
      Error = error,
    };
  }

  private static Task EmitUnfilteredInspectEventsAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    InputEvent press = new(KeyCode.A, KeyEventType.Press, "/dev/input/event1", "TestKbd", 1);
    InputEvent repeat = new(KeyCode.A, KeyEventType.Repeat, "/dev/input/event1", "TestKbd", 2);
    InputEvent release = new(
        KeyCode.None,
        KeyEventType.Release,
        "/dev/input/event1",
        "TestKbd",
        3);
    onEvent(in press);
    onEvent(in repeat);
    onEvent(in release);
    return Task.CompletedTask;
  }

  private static Task EmitFilteredInspectEventsAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    InputEvent byId = new(KeyCode.F13, KeyEventType.Press, "MatchFilter", "Other", 1);
    InputEvent byName = new(
        KeyCode.F14,
        KeyEventType.Press,
        "/dev/ev2",
        "My MatchFilter Pad",
        2);
    InputEvent unmatched = new(KeyCode.F15, KeyEventType.Press, "/dev/ev3", "Unrelated", 3);
    onEvent(in byId);
    onEvent(in byName);
    onEvent(in unmatched);
    return Task.CompletedTask;
  }

  private static async Task DeliverRealSighupOnFirstSessionAsync(
      Func<int> nextSessionIndex,
      TaskCompletionSource sighupDelivered,
      CancellationToken cancellationToken) {
    if (nextSessionIndex() != 1) {
      return;
    }

    Assert.Equal(0, PosixKill(Environment.ProcessId, _sighup));
    try {
      await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
    } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
      sighupDelivered.TrySetResult();
      throw;
    }
  }

  [DllImport("libc", EntryPoint = "signal", SetLastError = true)]
  private static extern nint PosixSignalHandler(int sig, nint handler);

  [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
  private static extern int PosixKill(int pid, int sig);
}
