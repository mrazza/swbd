using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Plugins.Exec;

namespace Switchboard.Tests;

public sealed class ExecPluginTests {
  private sealed class FakeRunningProcess : IRunningProcess {
    private readonly TaskCompletionSource _exitTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _disposedTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task DisposedTask => _disposedTcs.Task;

    public void CompleteExit() => _exitTcs.TrySetResult();

    public void FailExit(Exception exception) => _exitTcs.TrySetException(exception);

    public Task WaitForExitAsync(CancellationToken cancellationToken = default) => _exitTcs.Task;

    public void Dispose() => _disposedTcs.TrySetResult();
  }

  private sealed class RecordingProcessRunner : IProcessRunner {
    private readonly Func<ProcessStartInfo, IRunningProcess?> _onStart;

    public List<ProcessStartInfo> Starts { get; } = [];

    public RecordingProcessRunner(Func<ProcessStartInfo, IRunningProcess?>? onStart = null) {
      _onStart = onStart ?? (_ => {
        var process = new FakeRunningProcess();
        process.CompleteExit();
        return process;
      });
    }

    public IRunningProcess? Start(ProcessStartInfo startInfo) {
      Starts.Add(startInfo);
      return _onStart(startInfo);
    }
  }

  [Fact]
  public void PluginMetadataAndVersionFallbackAreExposed() {
    var plugin = new ExecPlugin();
    Assert.Equal("exec", plugin.Id);
    Assert.Equal("Command Execution", plugin.Name);
    Assert.NotNull(plugin.Version);
    Assert.Equal(new Version(0, 1, 0), ExecPlugin.ResolveVersion(null));
    Assert.Equal(new Version(2, 3, 4), ExecPlugin.ResolveVersion(new Version(2, 3, 4)));
  }

  [Fact]
  public void ExecConfigParsesDefaultsCustomCaseInsensitiveAndInvalidValues() {
    var logger = new CapturingLogger();

    var nullDefaults = ExecConfig.Parse(null, logger);
    Assert.Equal("/bin/sh", nullDefaults.DefaultShell);
    Assert.Empty(logger.Entries);

    using var arrayDoc = JsonDocument.Parse("[1, 2, 3]");
    var nonObjectDefaults = ExecConfig.Parse(arrayDoc.RootElement, logger);
    Assert.Equal("/bin/sh", nonObjectDefaults.DefaultShell);

    using var unrelatedDoc = JsonDocument.Parse("""{ "otherProp": "ignored" }""");
    var unrelated = ExecConfig.Parse(unrelatedDoc.RootElement, logger);
    Assert.Equal("/bin/sh", unrelated.DefaultShell);

    using var customDoc = JsonDocument.Parse("""{ "defaultShell": " /fake/shell " }""");
    var custom = ExecConfig.Parse(customDoc.RootElement, logger);
    Assert.Equal("/fake/shell", custom.DefaultShell);

    using var caseDoc = JsonDocument.Parse(
        """{ "other": 1, "DEFAULTSHELL": " /fake/upper-shell " }""");
    var caseInsensitive = ExecConfig.Parse(caseDoc.RootElement, logger);
    Assert.Equal("/fake/upper-shell", caseInsensitive.DefaultShell);

    using var nullShellDoc = JsonDocument.Parse("""{ "defaultShell": null }""");
    var nullShell = ExecConfig.Parse(nullShellDoc.RootElement, logger);
    Assert.Equal("/bin/sh", nullShell.DefaultShell);
    Assert.Empty(logger.Entries);

    using var emptyDoc = JsonDocument.Parse("""{ "defaultShell": "   " }""");
    var emptyWithLogger = ExecConfig.Parse(emptyDoc.RootElement, logger);
    Assert.Equal("/bin/sh", emptyWithLogger.DefaultShell);
    Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);

    // Also exercise null logger fallback (NullLogger.Instance, IsEnabled == false).
    var emptyWithoutLogger = ExecConfig.Parse(emptyDoc.RootElement);
    Assert.Equal("/bin/sh", emptyWithoutLogger.DefaultShell);

    using var nonStringDoc = JsonDocument.Parse("""{ "defaultShell": 123 }""");
    var nonStringWithLogger = ExecConfig.Parse(nonStringDoc.RootElement, logger);
    Assert.Equal("/bin/sh", nonStringWithLogger.DefaultShell);
    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Warning &&
             e.Message.Contains("must be a string", StringComparison.Ordinal));

    var nonStringWithoutLogger = ExecConfig.Parse(nonStringDoc.RootElement);
    Assert.Equal("/bin/sh", nonStringWithoutLogger.DefaultShell);
  }

  [Fact]
  public async Task InitializeAndExecuteValidateArgumentsAndCancellation() {
    var runner = new RecordingProcessRunner();
    await using var plugin = new ExecPlugin(runner);

    await Assert.ThrowsAsync<ArgumentNullException>(
        () => plugin.InitializeAsync(null!, null, CancellationToken.None));

    using var temp = new TempDirectoryScope("exec-init");
    var context = new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger());
    using var canceledCts = new CancellationTokenSource();
    await canceledCts.CancelAsync();

    await Assert.ThrowsAsync<OperationCanceledException>(
        () => plugin.InitializeAsync(context, null, canceledCts.Token));

    await plugin.InitializeAsync(context, null, CancellationToken.None);

    await Assert.ThrowsAsync<ArgumentNullException>(
        () => plugin.ExecuteAsync(null!, CancellationToken.None));

    Task canceledTask = plugin.ExecuteAsync(
        RunInvocation("cancel-test", TriggerPhase.Pressed, KeyCode.F13, new { command = "app" }),
        canceledCts.Token);
    Assert.True(canceledTask.IsCanceled);
    Assert.Empty(runner.Starts);
  }

  [Fact]
  public async Task RunPassesArgumentListLiterallyWithoutShellInterpretation() {
    using var temp = new TempDirectoryScope("exec-arglist");
    var runner = new RecordingProcessRunner();
    var logger = new CapturingLogger();
    await using var plugin = new ExecPlugin(runner);
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);

    const string maliciousArg1 = "; touch /should/not/exist";
    const string maliciousArg2 = "$(id)";
    const string spacedArg3 = "hello world";

    await plugin.ExecuteAsync(
        RunInvocation(
            "arg-test",
            TriggerPhase.Pressed,
            KeyCode.F13,
            new {
              command = "/fake/tool",
              args = new object[] { maliciousArg1, maliciousArg2, spacedArg3, 42 },
            }),
        CancellationToken.None);

    ProcessStartInfo startInfo = Assert.Single(runner.Starts);
    Assert.False(startInfo.UseShellExecute);
    Assert.True(startInfo.CreateNoWindow);
    Assert.Equal("/fake/tool", startInfo.FileName);
    Assert.Equal([maliciousArg1, maliciousArg2, spacedArg3], startInfo.ArgumentList);
    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Warning &&
             e.Message.Contains("non-string item", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunSetsSwitchboardEnvVarsCustomEnvRemovesNullEnvAndSetsWorkingDirectory() {
    using var temp = new TempDirectoryScope("exec-env");
    string workDir = temp.Combine("subdir");
    var runner = new RecordingProcessRunner();
    var logger = new CapturingLogger();
    await using var plugin = new ExecPlugin(runner);
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);

    using var paramsDoc = JsonDocument.Parse($$"""
      {
        "other": true,
        "COMMAND": "/fake/tool",
        "PHASE": "released",
        "WORKINGDIRECTORY": "{{workDir.Replace("\\", "\\\\", StringComparison.Ordinal)}}",
        "SHELL": false,
        "ARGS": null,
        "ENV": {
          "MY_CUSTOM": "custom-val",
          "PATH": null,
          "BAD_NUM": 123
        }
      }
      """);

    await plugin.ExecuteAsync(
        new ActionInvocation(
            "my-binding",
            "RUN",
            TriggerPhase.Released,
            paramsDoc.RootElement,
            KeyCode.MouseSide,
            ModifierMask.None),
        CancellationToken.None);

    ProcessStartInfo startInfo = Assert.Single(runner.Starts);
    Assert.Equal("/fake/tool", startInfo.FileName);
    Assert.Equal(workDir, startInfo.WorkingDirectory);
    Assert.Empty(startInfo.ArgumentList);
    Assert.Equal("released", startInfo.Environment["SWITCHBOARD_PHASE"]);
    Assert.Equal("my-binding", startInfo.Environment["SWITCHBOARD_BINDING"]);
    Assert.Equal("MouseSide", startInfo.Environment["SWITCHBOARD_KEY"]);
    Assert.Equal("custom-val", startInfo.Environment["MY_CUSTOM"]);
    Assert.False(startInfo.Environment.ContainsKey("PATH"));
    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Warning &&
             e.Message.Contains("BAD_NUM", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunFiltersByPhasePressedReleasedAndBoth() {
    using var temp = new TempDirectoryScope("exec-phase");
    var runner = new RecordingProcessRunner();
    await using var plugin = new ExecPlugin(runner);
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        null,
        CancellationToken.None);

    // Default phase ("pressed"): ignores Released, runs on Pressed.
    await plugin.ExecuteAsync(
        RunInvocation("p-only", TriggerPhase.Released, KeyCode.F13, new { command = "a" }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation("p-only", TriggerPhase.Pressed, KeyCode.F13, new { command = "a" }),
        CancellationToken.None);

    // Explicit null phase behaves as default ("pressed").
    using var nullPhaseDoc = JsonDocument.Parse("""{ "command": "a2", "phase": null }""");
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "p-null",
            "run",
            TriggerPhase.Pressed,
            nullPhaseDoc.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);

    // Phase "released": ignores Pressed, runs on Released.
    await plugin.ExecuteAsync(
        RunInvocation(
            "r-only",
            TriggerPhase.Pressed,
            KeyCode.F13,
            new { command = "b", phase = "released" }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation(
            "r-only",
            TriggerPhase.Released,
            KeyCode.F13,
            new { command = "b", phase = "released" }),
        CancellationToken.None);

    // Phase "both": runs on both Pressed and Released.
    await plugin.ExecuteAsync(
        RunInvocation(
            "b-both",
            TriggerPhase.Pressed,
            KeyCode.F14,
            new { command = "c", phase = "both" }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation(
            "b-both",
            TriggerPhase.Released,
            KeyCode.F14,
            new { command = "c", phase = "both" }),
        CancellationToken.None);

    Assert.Equal(5, runner.Starts.Count);
    Assert.Equal(["a", "a2", "b", "c", "c"], runner.Starts.Select(s => s.FileName));
    Assert.Equal("pressed", runner.Starts[0].Environment["SWITCHBOARD_PHASE"]);
    Assert.Equal("released", runner.Starts[2].Environment["SWITCHBOARD_PHASE"]);
    Assert.Equal("pressed", runner.Starts[3].Environment["SWITCHBOARD_PHASE"]);
    Assert.Equal("released", runner.Starts[4].Environment["SWITCHBOARD_PHASE"]);
  }

  [Fact]
  public async Task RunWithShellTrueUsesDefaultShellAndReturnsNonBlocking() {
    using var temp = new TempDirectoryScope("exec-shell");
    var pendingProcess = new FakeRunningProcess();
    var runner = new RecordingProcessRunner(_ => pendingProcess);

    await using var plugin = new ExecPlugin(runner);
    JsonElement pluginConfig = JsonSerializer.SerializeToElement(new {
      defaultShell = "/fake/custom-shell",
    });
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        pluginConfig,
        CancellationToken.None);

    await plugin.ExecuteAsync(
        RunInvocation(
            "shell-cmd",
            TriggerPhase.Pressed,
            KeyCode.F15,
            new {
              command = "my-pipeline --flag",
              shell = true,
            }),
        CancellationToken.None);

    // ExecuteAsync returned while the child process is still running.
    Assert.False(pendingProcess.DisposedTask.IsCompleted);
    ProcessStartInfo startInfo = Assert.Single(runner.Starts);
    Assert.Equal("/fake/custom-shell", startInfo.FileName);
    Assert.Equal(["-c", "my-pipeline --flag"], startInfo.ArgumentList);

    pendingProcess.CompleteExit();
    await pendingProcess.DisposedTask.WaitAsync(TimeSpan.FromSeconds(5));
  }

  [Fact]
  public async Task InvalidActionsParametersAndOptionalFieldsLogAndHandleGracefully() {
    using var temp = new TempDirectoryScope("exec-invalid");
    var runner = new RecordingProcessRunner();
    var logger = new CapturingLogger();
    await using var plugin = new ExecPlugin(runner);
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);

    // Unsupported actions covering every TryParseEnum branch.
    foreach (string badAction in new[] { "", "   ", "0", "-1", "unknown", "Run, 99" }) {
      await plugin.ExecuteAsync(
          new ActionInvocation(
              "bad-action",
              badAction,
              TriggerPhase.Pressed,
              null,
              KeyCode.F13,
              ModifierMask.None),
          CancellationToken.None);
    }

    // Missing and non-object params.
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "null-params",
            "run",
            TriggerPhase.Pressed,
            null,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);
    using var arrayParams = JsonDocument.Parse("[1]");
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "arr-params",
            "run",
            TriggerPhase.Pressed,
            arrayParams.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);

    // Non-string and invalid phase values.
    await plugin.ExecuteAsync(
        RunInvocation("bad-phase-type", TriggerPhase.Pressed, KeyCode.F13, new { phase = 42 }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation("bad-phase-val", TriggerPhase.Pressed, KeyCode.F13, new { phase = "nope" }),
        CancellationToken.None);

    // Missing, non-string, and whitespace command.
    await plugin.ExecuteAsync(
        RunInvocation("no-cmd", TriggerPhase.Pressed, KeyCode.F13, new { other = 1 }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation("num-cmd", TriggerPhase.Pressed, KeyCode.F13, new { command = 42 }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation("blank-cmd", TriggerPhase.Pressed, KeyCode.F13, new { command = "   " }),
        CancellationToken.None);

    Assert.Empty(runner.Starts);

    // Valid command with invalid optional fields (non-bool shell, non-string/null/blank wd,
    // non-array args, non-object/null env).
    using var messyParams1 = JsonDocument.Parse("""
      {
        "command": "/fake/messy1",
        "shell": "yes",
        "workingDirectory": 123,
        "args": "not-an-array",
        "env": "not-an-object"
      }
      """);
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "messy-1",
            "run",
            TriggerPhase.Pressed,
            messyParams1.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);

    using var messyParams2 = JsonDocument.Parse("""
      {
        "command": "/fake/messy2",
        "shell": null,
        "workingDirectory": null,
        "env": null
      }
      """);
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "messy-2",
            "run",
            TriggerPhase.Pressed,
            messyParams2.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);

    using var messyParams3 = JsonDocument.Parse("""
      {
        "command": "/fake/messy3",
        "workingDirectory": "   "
      }
      """);
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "messy-3",
            "run",
            TriggerPhase.Pressed,
            messyParams3.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);

    Assert.Equal(3, runner.Starts.Count);
    Assert.All(runner.Starts, s => Assert.Equal(string.Empty, s.WorkingDirectory));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Unsupported action", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("missing required 'params'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("non-string 'phase'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("invalid 'phase'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("non-empty string 'command'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("must be a boolean", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("non-string 'workingDirectory'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("non-array 'args'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("non-object 'env'", StringComparison.Ordinal));
  }

  [Fact]
  public async Task ProcessStartAndReapFailurePathsAreLoggedAndDisposed() {
    using var temp = new TempDirectoryScope("exec-failures");
    var logger = new CapturingLogger();

    // 1. Runner throws on Start.
    var throwingRunner = new RecordingProcessRunner(
        _ => throw new InvalidOperationException("boom start"));
    await using (var plugin = new ExecPlugin(throwingRunner)) {
      await plugin.InitializeAsync(
          new PluginContext("exec", temp.Path, temp.Path, logger),
          null,
          CancellationToken.None);
      await plugin.ExecuteAsync(
          RunInvocation("throw-start", TriggerPhase.Pressed, KeyCode.F13, new { command = "bad" }),
          CancellationToken.None);
    }

    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Error &&
             e.Message.Contains("failed to start", StringComparison.Ordinal));

    // 2. Runner returns null (no new process launched).
    var nullRunner = new RecordingProcessRunner(_ => null);
    await using (var plugin = new ExecPlugin(nullRunner)) {
      await plugin.InitializeAsync(
          new PluginContext("exec", temp.Path, temp.Path, logger),
          null,
          CancellationToken.None);
      await plugin.ExecuteAsync(
          RunInvocation("null-start", TriggerPhase.Pressed, KeyCode.F13, new { command = "noop" }),
          CancellationToken.None);
    }

    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Warning &&
             e.Message.Contains("did not launch", StringComparison.Ordinal));

    // 3. Process throws during WaitForExitAsync; error is logged and process is still disposed.
    var failingProcess = new FakeRunningProcess();
    failingProcess.FailExit(new InvalidOperationException("wait failed"));
    var waitFailRunner = new RecordingProcessRunner(_ => failingProcess);
    await using (var plugin = new ExecPlugin(waitFailRunner)) {
      await plugin.InitializeAsync(
          new PluginContext("exec", temp.Path, temp.Path, logger),
          null,
          CancellationToken.None);
      await plugin.ExecuteAsync(
          RunInvocation("wait-fail", TriggerPhase.Pressed, KeyCode.F13, new { command = "flaky" }),
          CancellationToken.None);

      await failingProcess.DisposedTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Warning &&
             e.Message.Contains("error waiting", StringComparison.Ordinal));
  }

  [Fact]
  public async Task SystemProcessRunnerHermeticallyStartsAndReapsCurrentRuntimeProcess() {
    // 1. Null-return branch via injected start delegate.
    var nullStartRunner = new SystemProcessRunner(_ => null);
    Assert.Null(nullStartRunner.Start(new ProcessStartInfo("unused")));

    // 2. Default ExecPlugin ctor with guaranteed non-existent path inside temp dir.
    using var temp = new TempDirectoryScope("exec-sys");
    var logger = new CapturingLogger();
    string missingBinary = temp.Combine("definitely-does-not-exist-binary");
    await using var plugin = new ExecPlugin();
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation(
            "missing-bin",
            TriggerPhase.Pressed,
            KeyCode.F13,
            new { command = missingBinary }),
        CancellationToken.None);

    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Error &&
             e.Message.Contains("failed to start", StringComparison.Ordinal));

    // 3. Real SystemProcessRunner.Instance launching the current .NET process binary itself
    //    (strictly hermetic; no external OS utilities or PATH lookup).
    string processPath = Environment.ProcessPath!;
    Assert.False(string.IsNullOrWhiteSpace(processPath));
    var startInfo = new ProcessStartInfo {
      FileName = processPath,
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    startInfo.ArgumentList.Add("--version");

    using IRunningProcess? running = SystemProcessRunner.Instance.Start(startInfo);
    Assert.NotNull(running);
    await running.WaitForExitAsync(CancellationToken.None);
  }

  [Fact]
  public void LogMessagesSkipFormattingWhenLoggerIsDisabled() {
    ILogger disabled = NullLogger.Instance;
    Log.EmptyDefaultShell(disabled, "/bin/sh");
    Log.NonStringDefaultShell(disabled, "/bin/sh");
    Log.UnsupportedAction(disabled, "bad", "b1");
    Log.MissingParamsObject(disabled, "b1");
    Log.NonStringWorkingDirectory(disabled, "b1");
    Log.NonArrayArgs(disabled, "b1");
    Log.NonStringArgItem(disabled, "b1");
    Log.NonStringEnvEntry(disabled, "b1", "K");
    Log.NonObjectEnv(disabled, "b1");
    Log.NonStringPhase(disabled, "b1");
    Log.InvalidPhaseValue(disabled, "b1", "bad");
    Log.MissingCommand(disabled, "b1");
    Log.NonBooleanProperty(disabled, "b1", "shell", false);
    Log.FailedToStartCommand(disabled, new InvalidOperationException("x"), "b1", "cmd");
    Log.ProcessDidNotLaunch(disabled, "b1");
    Log.ErrorWaitingForProcess(disabled, "b1", "cmd", "err");
  }

  private static ActionInvocation RunInvocation(
      string bindingId,
      TriggerPhase phase,
      KeyCode key,
      object parameters) {
    JsonElement elem = JsonSerializer.SerializeToElement(parameters);
    return new ActionInvocation(
        bindingId,
        "run",
        phase,
        elem,
        key,
        ModifierMask.None);
  }
}
