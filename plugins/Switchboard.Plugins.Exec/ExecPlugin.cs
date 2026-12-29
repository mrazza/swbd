using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Plugins.Exec;

/// <summary>
/// Switchboard plugin that launches external commands non-blockingly on hotkey events.
/// </summary>
public sealed class ExecPlugin : IHotkeyPlugin {
  private static readonly Version _version =
      typeof(ExecPlugin).Assembly.GetName().Version ?? new Version(0, 1, 0);

  private readonly IProcessRunner _processRunner;

  /// <inheritdoc />
  public string Id => "exec";

  /// <inheritdoc />
  public string Name => "Command Execution";

  /// <inheritdoc />
  public Version Version => _version;

  private ExecConfig _config = new();
  private ILogger _logger = NullLogger.Instance;

  /// <summary>
  /// Initializes a new instance of <see cref="ExecPlugin"/>.
  /// </summary>
  public ExecPlugin()
      : this(SystemProcessRunner.Instance) {
  }

  /// <summary>
  /// Initializes a new instance of <see cref="ExecPlugin"/> with a custom process runner.
  /// </summary>
  internal ExecPlugin(IProcessRunner processRunner) {
    _processRunner = processRunner;
  }

  /// <inheritdoc />
  public Task InitializeAsync(
      PluginContext context,
      JsonElement? config,
      CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(context);
    cancellationToken.ThrowIfCancellationRequested();

    _logger = context.Logger;
    _config = ExecConfig.Parse(config, context.Logger);
    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public Task ExecuteAsync(ActionInvocation invocation, CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(invocation);
    if (cancellationToken.IsCancellationRequested) {
      return Task.FromCanceled(cancellationToken);
    }

    if (!TryParseEnum<ExecAction>(invocation.Action, out _)) {
      Log.UnsupportedAction(_logger, invocation.Action, invocation.BindingId);
      return Task.CompletedTask;
    }

    if (invocation.Parameters is not { ValueKind: JsonValueKind.Object } parameters) {
      Log.MissingParamsObject(_logger, invocation.BindingId);
      return Task.CompletedTask;
    }

    if (!ShouldRunForPhase(parameters, invocation.Phase, invocation.BindingId)) {
      return Task.CompletedTask;
    }

    if (!TryGetRequiredCommand(parameters, invocation.BindingId, out string command)) {
      return Task.CompletedTask;
    }

    bool useShell = TryGetBool(parameters, "shell", false, invocation.BindingId);
    ProcessStartInfo startInfo = BuildStartInfo(parameters, invocation, command, useShell);

    StartAndReapProcess(startInfo, invocation.BindingId);
    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public ValueTask DisposeAsync() {
    return ValueTask.CompletedTask;
  }

  private ProcessStartInfo BuildStartInfo(
      JsonElement parameters,
      ActionInvocation invocation,
      string command,
      bool useShell) {
    var startInfo = new ProcessStartInfo {
      UseShellExecute = false,
      CreateNoWindow = true,
    };

    if (useShell) {
      startInfo.FileName = _config.DefaultShell;
      startInfo.ArgumentList.Add("-c");
      startInfo.ArgumentList.Add(command);
    } else {
      startInfo.FileName = command;
      AppendArguments(parameters, startInfo, invocation.BindingId);
    }

    if (TryGetPropertyIgnoreCase(parameters, "workingDirectory", out JsonElement wdElement)) {
      if (wdElement.ValueKind == JsonValueKind.String) {
        string? workingDirectory = wdElement.GetString();
        if (!string.IsNullOrWhiteSpace(workingDirectory)) {
          startInfo.WorkingDirectory = workingDirectory;
        }
      } else if (wdElement.ValueKind != JsonValueKind.Null) {
        Log.NonStringWorkingDirectory(_logger, invocation.BindingId);
      }
    }

    ApplyEnvironment(parameters, startInfo, invocation);
    return startInfo;
  }

  private void AppendArguments(
      JsonElement parameters,
      ProcessStartInfo startInfo,
      string bindingId) {
    if (!TryGetPropertyIgnoreCase(parameters, "args", out JsonElement argsElement) ||
        argsElement.ValueKind == JsonValueKind.Null) {
      return;
    }

    if (argsElement.ValueKind != JsonValueKind.Array) {
      Log.NonArrayArgs(_logger, bindingId);
      return;
    }

    foreach (JsonElement item in argsElement.EnumerateArray()) {
      if (item.ValueKind == JsonValueKind.String) {
        startInfo.ArgumentList.Add(item.GetString()!);
      } else {
        Log.NonStringArgItem(_logger, bindingId);
      }
    }
  }

  private void ApplyEnvironment(
      JsonElement parameters,
      ProcessStartInfo startInfo,
      ActionInvocation invocation) {
    if (TryGetPropertyIgnoreCase(parameters, "env", out JsonElement envElement) &&
        envElement.ValueKind != JsonValueKind.Null) {
      if (envElement.ValueKind == JsonValueKind.Object) {
        foreach (JsonProperty entry in envElement.EnumerateObject()) {
          if (entry.Value.ValueKind == JsonValueKind.String) {
            startInfo.Environment[entry.Name] = entry.Value.GetString();
          } else if (entry.Value.ValueKind == JsonValueKind.Null) {
            startInfo.Environment.Remove(entry.Name);
          } else {
            Log.NonStringEnvEntry(_logger, invocation.BindingId, entry.Name);
          }
        }
      } else {
        Log.NonObjectEnv(_logger, invocation.BindingId);
      }
    }

    string phaseValue = invocation.Phase == TriggerPhase.Pressed ? "pressed" : "released";
    startInfo.Environment["SWITCHBOARD_PHASE"] = phaseValue;
    startInfo.Environment["SWITCHBOARD_BINDING"] = invocation.BindingId;
    startInfo.Environment["SWITCHBOARD_KEY"] = invocation.TriggerKey.ToString();
  }

  private bool ShouldRunForPhase(
      JsonElement parameters,
      TriggerPhase actualPhase,
      string bindingId) {
    ExecPhase configuredPhase = ExecPhase.Pressed;
    if (TryGetPropertyIgnoreCase(parameters, "phase", out JsonElement phaseElement) &&
        phaseElement.ValueKind != JsonValueKind.Null) {
      if (phaseElement.ValueKind != JsonValueKind.String) {
        Log.NonStringPhase(_logger, bindingId);
        return false;
      }

      string rawPhase = phaseElement.GetString()!;
      if (!TryParseEnum(rawPhase, out configuredPhase)) {
        Log.InvalidPhaseValue(_logger, bindingId, rawPhase);
        return false;
      }
    }

    return configuredPhase == ExecPhase.Both ||
        (configuredPhase == ExecPhase.Pressed && actualPhase == TriggerPhase.Pressed) ||
        (configuredPhase == ExecPhase.Released && actualPhase == TriggerPhase.Released);
  }

  private bool TryGetRequiredCommand(
      JsonElement parameters,
      string bindingId,
      out string command) {
    if (TryGetPropertyIgnoreCase(parameters, "command", out JsonElement cmdElement) &&
        cmdElement.ValueKind == JsonValueKind.String) {
      string? value = cmdElement.GetString();
      if (!string.IsNullOrWhiteSpace(value)) {
        command = value;
        return true;
      }
    }

    Log.MissingCommand(_logger, bindingId);
    command = string.Empty;
    return false;
  }

  private bool TryGetBool(
      JsonElement parameters,
      string propertyName,
      bool defaultValue,
      string bindingId) {
    if (!TryGetPropertyIgnoreCase(parameters, propertyName, out JsonElement element) ||
        element.ValueKind == JsonValueKind.Null) {
      return defaultValue;
    }

    if (element.ValueKind == JsonValueKind.True) {
      return true;
    }

    if (element.ValueKind == JsonValueKind.False) {
      return false;
    }

    Log.NonBooleanProperty(_logger, bindingId, propertyName, defaultValue);
    return defaultValue;
  }

  [SuppressMessage(
      "Design",
      "CA1031:Do not catch general exception types",
      Justification = "Process launch failures must be logged without crashing the daemon loop.")]
  private void StartAndReapProcess(ProcessStartInfo startInfo, string bindingId) {
    IRunningProcess? process;
    try {
      process = _processRunner.Start(startInfo);
    } catch (Exception ex) {
      Log.FailedToStartCommand(_logger, ex, bindingId, startInfo.FileName);
      return;
    }

    if (process is null) {
      Log.ProcessDidNotLaunch(_logger, bindingId);
      return;
    }

    _ = ReapProcessAsync(process, startInfo.FileName, bindingId);
  }

  [SuppressMessage(
      "Design",
      "CA1031:Do not catch general exception types",
      Justification = "Background process reaping must not emit unobserved task exceptions.")]
  private async Task ReapProcessAsync(IRunningProcess process, string command, string bindingId) {
    try {
      await process.WaitForExitAsync().ConfigureAwait(false);
    } catch (Exception ex) {
      Log.ErrorWaitingForProcess(_logger, bindingId, command, ex.Message);
    } finally {
      process.Dispose();
    }
  }

  private static bool TryParseEnum<TEnum>(string value, out TEnum parsed)
      where TEnum : struct, Enum {
    if (!string.IsNullOrWhiteSpace(value) &&
        !char.IsDigit(value[0]) &&
        value[0] != '-' &&
        Enum.TryParse(value, ignoreCase: true, out parsed) &&
        Enum.IsDefined(parsed)) {
      return true;
    }

    parsed = default;
    return false;
  }

  private static bool TryGetPropertyIgnoreCase(
      JsonElement element,
      string name,
      out JsonElement value) {
    if (element.TryGetProperty(name, out value)) {
      return true;
    }

    foreach (JsonProperty property in element.EnumerateObject()) {
      if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) {
        value = property.Value;
        return true;
      }
    }

    value = default;
    return false;
  }
}
