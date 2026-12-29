using System.CommandLine;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Daemon;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class ProgramTests {
  private sealed class NoopDisposable : IDisposable {
    public void Dispose() {
    }
  }

  [Fact]
  public async Task MainInvokesHelpAndVersionCleanly() {
    using var seams = new CoreSeamScope();
    using var outWriter = new StringWriter();
    using var errWriter = new StringWriter();
    Program._output = outWriter;
    Program._error = errWriter;

    int exitCode = await Program.Main(["--version"]);

    Assert.Equal(0, exitCode);
    Assert.False(string.IsNullOrWhiteSpace(outWriter.ToString()));
  }

  [Fact]
  public async Task DevicesCommandPrintsEmptyAndAllDevicePermissionCategories() {
    using var seams = new CoreSeamScope();
    using var outWriter = new StringWriter();
    Program._output = outWriter;
    Program._error = TextWriter.Null;

    var provider = new HermeticInputProvider();
    Program._createInputProvider = (_, _) => provider;

    // 1. No devices.
    int emptyExit = await Program.Main(["devices"]);
    Assert.Equal(0, emptyExit);
    Assert.Contains("No /dev/input/event* input devices found.", outWriter.ToString());

    // 2. Accessible, inaccessible-keyboard, inaccessible-mouse, inaccessible-neither.
    outWriter.GetStringBuilder().Clear();
    IReadOnlySet<KeyCode> keys = new HashSet<KeyCode>([KeyCode.A, KeyCode.B]);
    provider.Devices = [
      new InputDeviceInfo("/dev/input/event0", "Kbd", "/dev/input/event0", true, false, keys, true),
      new InputDeviceInfo("/dev/input/event1", "LockedKbd", "/dev/input/event1", true, false, keys, false),
      new InputDeviceInfo("/dev/input/event2", "LockedMouse", "/dev/input/event2", false, true, keys, false),
      new InputDeviceInfo("/dev/input/event3", "LockedOther", "/dev/input/event3", false, false, keys, false),
    ];

    int listExit = await Program.Main(["devices"]);
    Assert.Equal(0, listExit);
    string output = outWriter.ToString();
    Assert.Contains("\"Kbd\"  [keyboard=True, mouse=False, keys=2]", output);
    Assert.Contains("\"LockedKbd\"  [keyboard=True, mouse=False, keys=2, permission denied]", output);
    Assert.Contains("\"LockedMouse\"  [keyboard=False, mouse=True, keys=2, permission denied]", output);
    Assert.Contains("\"LockedOther\"  [permission denied]", output);
  }

  [Fact]
  public async Task ValidateCommandCoversLoadFailureValidWithWarningsAndInvalidConfig() {
    using var temp = new TempDirectoryScope("program-validate");
    using var env = new EnvironmentVariableScope();
    using var seams = new CoreSeamScope();
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    using var outWriter = new StringWriter();
    using var errWriter = new StringWriter();
    Program._output = outWriter;
    Program._error = errWriter;

    // 1. Missing file -> load failure (exit 1).
    int missingExit = await Program.Main(["validate", "--config", temp.Combine("missing.json")]);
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

    int validExit = await Program.Main(["validate", "-c", validWarnPath]);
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

    int invalidExit = await Program.Main(["validate", "-c", invalidPath]);
    Assert.Equal(1, invalidExit);
    Assert.Contains("Error:", errWriter.ToString());
    Assert.Contains("is invalid", errWriter.ToString());
  }

  [Fact]
  public async Task InspectCommandHandlesEventsFilteringUnknownKeyCancellationAndFailure() {
    using var seams = new CoreSeamScope();
    using var outWriter = new StringWriter();
    using var errWriter = new StringWriter();
    Program._output = outWriter;
    Program._error = errWriter;

    // 1. No filter: emits Press, skips Repeat, prints Release, prints UNKNOWN for KeyCode.None.
    var provider1 = new HermeticInputProvider {
      CustomRunAsync = (_, onEvent, _) => {
        InputEvent press = new(KeyCode.A, KeyEventType.Press, "/dev/input/event1", "TestKbd", 1);
        InputEvent repeat = new(KeyCode.A, KeyEventType.Repeat, "/dev/input/event1", "TestKbd", 2);
        InputEvent release = new(KeyCode.None, KeyEventType.Release, "/dev/input/event1", "TestKbd", 3);
        onEvent(in press);
        onEvent(in repeat);
        onEvent(in release);
        return Task.CompletedTask;
      },
    };
    Program._createInputProvider = (_, _) => provider1;

    int exit1 = await Program.Main(["inspect"]);
    Assert.Equal(0, exit1);
    string output1 = outWriter.ToString();
    Assert.Contains("Inspecting input events (Ctrl+C to stop)...", output1);
    Assert.Contains("KEY_A", output1);
    Assert.Contains("UNKNOWN", output1);
    Assert.DoesNotContain("Repeat", output1);

    // 2. With filter: matches by DeviceId, matches by DeviceName substring, skips non-matching.
    outWriter.GetStringBuilder().Clear();
    var provider2 = new HermeticInputProvider {
      CustomRunAsync = (_, onEvent, _) => {
        InputEvent byId = new(KeyCode.F13, KeyEventType.Press, "MatchFilter", "Other", 1);
        InputEvent byName = new(KeyCode.F14, KeyEventType.Press, "/dev/ev2", "My MatchFilter Pad", 2);
        InputEvent unmatched = new(KeyCode.F15, KeyEventType.Press, "/dev/ev3", "Unrelated", 3);
        onEvent(in byId);
        onEvent(in byName);
        onEvent(in unmatched);
        return Task.CompletedTask;
      },
    };
    Program._createInputProvider = (_, _) => provider2;

    int exit2 = await Program.Main(["inspect", "--device", "matchfilter"]);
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
    Program._createInputProvider = (_, _) => provider3;
    RootCommand root3 = Program.BuildRootCommand();
    int exit3 = await root3.Parse(["inspect"]).InvokeAsync(cancellationToken: cancelCts.Token);
    Assert.Equal(0, exit3);

    // 4. Uncanceled OperationCanceledException and general Exception return 1 and log InspectFailed.
    var capturingLf = new CapturingLoggerFactory();
    Program._createLoggerFactory = _ => capturingLf;
    var provider4 = new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => throw new OperationCanceledException("spurious"),
    };
    Program._createInputProvider = (_, _) => provider4;
    int exit4 = await Program.Main(["inspect"]);
    Assert.Equal(1, exit4);
    Assert.Contains(capturingLf.Entries, e => e.Message.Contains("Inspect failed"));
  }

  [Fact]
  public async Task RunAndRootCommandsCoverSuccessCancellationFailureAndRealPosixSighup() {
    using var temp = new TempDirectoryScope("program-run");
    using var env = new EnvironmentVariableScope();
    using var seams = new CoreSeamScope();
    env.Set("XDG_STATE_HOME", temp.Combine("state"));
    env.Set("XDG_DATA_HOME", temp.Combine("data"));

    Program._output = TextWriter.Null;
    Program._error = TextWriter.Null;

    string validConfig = temp.Combine("config.json");
    await File.WriteAllTextAsync(validConfig, """{ "bindings": [] }""");

    // 1. Root command with intercepted PosixSignalRegistration seam invokes SIGHUP callback,
    //    verifying ctx.Cancel = true and host.RequestReload() reloads into session 2.
    Action<PosixSignalContext>? capturedHandler = null;
    PosixSignal? capturedSignal = null;
    Program._createPosixSignalRegistration = (sig, handler) => {
      capturedSignal = sig;
      capturedHandler = handler;
      return new NoopDisposable();
    };

    var sighupDelivered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    int sessionIndex = 0;
    var providerForReload = new HermeticInputProvider {
      CustomRunAsync = async (_, _, ct) => {
        if (Interlocked.Increment(ref sessionIndex) == 1) {
          Assert.Equal(PosixSignal.SIGHUP, capturedSignal);
          Assert.NotNull(capturedHandler);
          var signalContext = new PosixSignalContext(PosixSignal.SIGHUP);
          capturedHandler(signalContext);
          Assert.True(signalContext.Cancel);
          try {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
          } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            sighupDelivered.TrySetResult();
            throw;
          }
        }
        // Second session after SIGHUP reload returns immediately -> RunDaemonAsync exits 0.
      },
    };
    Program._createInputProvider = (_, _) => providerForReload;

    int exitRoot = await Program.Main(["--config", validConfig, "--log-level", "warning"]);
    Assert.Equal(0, exitRoot);
    Assert.True(sighupDelivered.Task.IsCompletedSuccessfully);
    Assert.Equal(2, sessionIndex);

    // 1b. Also verify real PosixSignalRegistration.Create succeeds and disposes cleanly.
    Program._createPosixSignalRegistration = PosixSignalRegistration.Create;
    Program._createInputProvider = (_, _) => new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => Task.CompletedTask,
    };
    Assert.Equal(0, await Program.Main(["run", "-c", validConfig]));

    // 2. `run` subcommand canceled during plugin initialization throws OperationCanceledException
    //    from DaemonHost.RunAsync -> RunDaemonAsync catches when cancellationToken is requested and returns 0.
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
    Program._createInputProvider = (_, _) => new HermeticInputProvider();
    RootCommand rootCancel = Program.BuildRootCommand();
    int exitCancel = await rootCancel.Parse(["run", "-c", cancelConfigPath])
        .InvokeAsync(cancellationToken: runCts.Token);
    Assert.Equal(0, exitCancel);

    // 3. `run` subcommand with invalid config returns 1 and logs DaemonFailed.
    var capturingLf = new CapturingLoggerFactory();
    Program._createLoggerFactory = _ => capturingLf;
    int exitFail = await Program.Main(["run", "-c", temp.Combine("does-not-exist.json")]);
    Assert.Equal(1, exitFail);
    Assert.Contains(capturingLf.Entries, e => e.Message.Contains("Daemon failed"));

    // 4. `run` subcommand where provider throws uncanceled OperationCanceledException -> returns 1.
    var providerOce = new HermeticInputProvider {
      CustomRunAsync = (_, _, _) => throw new OperationCanceledException("spurious"),
    };
    Program._createInputProvider = (_, _) => providerOce;
    int exitOce = await Program.Main(["run", "-c", validConfig]);
    Assert.Equal(1, exitOce);
  }

  [Fact]
  public async Task DefaultInputProviderFactoryCreatesLinuxProviderWithoutDeviceIo() {
    using ILoggerFactory lf = NullLoggerFactory.Instance;
    await using IInputProvider swbdProvider = Program._createInputProvider(lf, "swbd");
    await using IInputProvider inspectProvider = Program._createInputProvider(lf, "inspect");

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
}
