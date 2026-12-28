using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Switchboard plugin that forwards virtual button press and release events to TeamSpeak 6.
/// </summary>
public sealed class Ts6Plugin : IHotkeyPlugin {
  private static readonly Version _version =
      typeof(Ts6Plugin).Assembly.GetName().Version ?? new Version(0, 1, 0);

  private readonly Lock _stateLock = new();
  private readonly HashSet<string> _pressedButtons = new(StringComparer.Ordinal);
  private readonly Dictionary<long, Task> _activeTaps = [];
  private readonly CancellationTokenSource _disposeCts = new();

  /// <inheritdoc />
  public string Id => "ts6";

  /// <inheritdoc />
  public string Name => "TeamSpeak 6 Remote Apps";

  /// <inheritdoc />
  public Version Version => _version;

  private Ts6Client? _client;
  private ILogger _logger = NullLogger.Instance;
  private long _nextTapId;
  private bool _disposed;

  /// <inheritdoc />
  public Task InitializeAsync(
      PluginContext context,
      JsonElement? config,
      CancellationToken cancellationToken) {
    var ts6Config = Ts6Config.Parse(config);
    _logger = context.Logger;
    _client = new Ts6Client(ts6Config, context.StateDirectory, context.Logger);
    _client.Start();
    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public async Task ExecuteAsync(
      ActionInvocation invocation,
      CancellationToken cancellationToken) {
    Ts6Client? client = _client;
    if (_disposed || client is null) {
      return;
    }

    string? button = GetStringParameter(invocation.Parameters, "button");
    if (string.IsNullOrWhiteSpace(button)) {
      Log.MissingButtonParameter(_logger, invocation.BindingId);
      return;
    }

    if (!TryParseAction(invocation.Action, out Ts6Action action)) {
      Log.UnknownAction(_logger, invocation.Action, invocation.BindingId);
      return;
    }

    switch (action) {
      case Ts6Action.Button: {
          bool isTap = GetBoolParameter(invocation.Parameters, "tap") ?? false;
          if (isTap) {
            if (invocation.Phase == TriggerPhase.Pressed) {
              int durationMs = GetInt32Parameter(invocation.Parameters, "durationMs") ?? 50;
              await ExecuteTapAsync(client, button, durationMs, cancellationToken)
                  .ConfigureAwait(false);
            }
            return;
          }

          if (invocation.Phase == TriggerPhase.Pressed) {
            lock (_stateLock) {
              if (_disposed) {
                return;
              }
              _pressedButtons.Add(button);
            }
            await client.SendButtonPressAsync(button, state: true, cancellationToken)
                .ConfigureAwait(false);
          } else if (invocation.Phase == TriggerPhase.Released) {
            lock (_stateLock) {
              _pressedButtons.Remove(button);
            }
            await client.SendButtonPressAsync(button, state: false, cancellationToken)
                .ConfigureAwait(false);
          }
          return;
        }

      case Ts6Action.Tap: {
          if (invocation.Phase == TriggerPhase.Pressed) {
            int durationMs = GetInt32Parameter(invocation.Parameters, "durationMs") ?? 50;
            await ExecuteTapAsync(client, button, durationMs, cancellationToken)
                .ConfigureAwait(false);
          }
          return;
        }
    }
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    Task[] pendingTaps;
    lock (_stateLock) {
      if (_disposed) {
        return;
      }
      _disposed = true;
      pendingTaps = [.. _activeTaps.Values];
    }

    await _disposeCts.CancelAsync().ConfigureAwait(false);

    if (pendingTaps.Length > 0) {
      try {
        await Task.WhenAll(pendingTaps).ConfigureAwait(false);
      } catch (Exception ex) when (ex is OperationCanceledException) {
        // Expected on disposal.
      }
    }

    string[] remainingButtons;
    lock (_stateLock) {
      remainingButtons = [.. _pressedButtons];
      _pressedButtons.Clear();
    }

    if (_client is not null) {
      foreach (string button in remainingButtons) {
        await _client.SendButtonPressAsync(button, state: false, CancellationToken.None)
            .ConfigureAwait(false);
      }

      await _client.DisposeAsync().ConfigureAwait(false);
    }

    _disposeCts.Dispose();
  }

  private async Task ExecuteTapAsync(
      Ts6Client client,
      string button,
      int durationMs,
      CancellationToken cancellationToken) {
    int clampedDurationMs = Math.Max(1, durationMs);

    lock (_stateLock) {
      if (_disposed) {
        return;
      }
      _pressedButtons.Add(button);
    }

    await client.SendButtonPressAsync(button, state: true, cancellationToken)
        .ConfigureAwait(false);

    long tapId = Interlocked.Increment(ref _nextTapId);
    Task tapTask = ReleaseTapAfterDelayAsync(client, button, clampedDurationMs, tapId);

    lock (_stateLock) {
      if (!_disposed && !tapTask.IsCompleted) {
        _activeTaps[tapId] = tapTask;
      }
    }
  }

  private async Task ReleaseTapAfterDelayAsync(
      Ts6Client client,
      string button,
      int durationMs,
      long tapId) {
    try {
      try {
        await Task.Delay(durationMs, _disposeCts.Token).ConfigureAwait(false);
      } catch (OperationCanceledException) {
        // Release immediately on plugin disposal.
      }

      bool shouldRelease;
      lock (_stateLock) {
        shouldRelease = _pressedButtons.Remove(button);
      }

      if (shouldRelease) {
        await client.SendButtonPressAsync(button, state: false, CancellationToken.None)
            .ConfigureAwait(false);
      }
    } catch (Exception ex) {
      Log.FailedToReleaseTappedButton(_logger, ex, button);
    } finally {
      lock (_stateLock) {
        _activeTaps.Remove(tapId);
      }
    }
  }

  private static bool TryParseAction(string value, out Ts6Action action) {
    if (!string.IsNullOrWhiteSpace(value) &&
        !char.IsDigit(value[0]) &&
        value[0] != '-' &&
        Enum.TryParse(value, ignoreCase: true, out action) &&
        Enum.IsDefined(action)) {
      return true;
    }

    action = default;
    return false;
  }

  private static string? GetStringParameter(JsonElement? parameters, string name) {
    if (parameters is not { ValueKind: JsonValueKind.Object } obj) {
      return null;
    }

    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
          prop.Value.ValueKind == JsonValueKind.String) {
        return prop.Value.GetString();
      }
    }

    return null;
  }

  private static bool? GetBoolParameter(JsonElement? parameters, string name) {
    if (parameters is not { ValueKind: JsonValueKind.Object } obj) {
      return null;
    }

    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) {
        if (prop.Value.ValueKind == JsonValueKind.True) {
          return true;
        }
        if (prop.Value.ValueKind == JsonValueKind.False) {
          return false;
        }
      }
    }

    return null;
  }

  private static int? GetInt32Parameter(JsonElement? parameters, string name) {
    if (parameters is not { ValueKind: JsonValueKind.Object } obj) {
      return null;
    }

    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
          prop.Value.ValueKind == JsonValueKind.Number &&
          prop.Value.TryGetInt32(out int value)) {
        return value;
      }
    }

    return null;
  }
}
