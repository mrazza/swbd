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

  private readonly Func<Ts6Config, string, ILogger, ITs6Client> _clientFactory;
  private readonly TimeProvider _timeProvider;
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

  private ITs6Client? _client;
  private ILogger _logger = NullLogger.Instance;
  private long _nextTapId;
  private bool _disposed;

  /// <summary>
  /// Initializes a new instance of <see cref="Ts6Plugin"/>.
  /// </summary>
  public Ts6Plugin()
      : this(
          static (config, stateDirectory, logger) => new Ts6Client(config, stateDirectory, logger),
          TimeProvider.System) {
  }

  /// <summary>
  /// Initializes a new instance of <see cref="Ts6Plugin"/> with a custom client factory and time
  /// provider.
  /// </summary>
  internal Ts6Plugin(
      Func<Ts6Config, string, ILogger, ITs6Client> clientFactory,
      TimeProvider? timeProvider = null) {
    _clientFactory = clientFactory;
    _timeProvider = timeProvider ?? TimeProvider.System;
  }

  /// <inheritdoc />
  public Task InitializeAsync(
      PluginContext context,
      JsonElement? config,
      CancellationToken cancellationToken) {
    var ts6Config = Ts6Config.Parse(config);
    _logger = context.Logger;
    _client = _clientFactory(ts6Config, context.StateDirectory, context.Logger);
    _client.Start();
    return Task.CompletedTask;
  }

  /// <inheritdoc />
  public async Task ExecuteAsync(
      ActionInvocation invocation,
      CancellationToken cancellationToken) {
    bool isDisposedOrUninitialized;
    ITs6Client? client;
    lock (_stateLock) {
      client = _client;
      isDisposedOrUninitialized = _disposed || client is null;
    }

    if (isDisposedOrUninitialized) {
      return;
    }

    if (invocation.Parameters is not { ValueKind: JsonValueKind.Object } parameters) {
      Log.MissingButtonParameter(_logger, invocation.BindingId);
      return;
    }

    string? button = GetStringParameter(parameters, "button");
    if (string.IsNullOrWhiteSpace(button)) {
      Log.MissingButtonParameter(_logger, invocation.BindingId);
      return;
    }

    if (!TryParseAction(invocation.Action, out Ts6Action action)) {
      Log.UnknownAction(_logger, invocation.Action, invocation.BindingId);
      return;
    }

    bool isTap = action == Ts6Action.Tap || (GetBoolParameter(parameters, "tap") ?? false);
    if (isTap) {
      if (invocation.Phase == TriggerPhase.Pressed) {
        int durationMs = GetInt32Parameter(parameters, "durationMs") ?? 50;
        await ExecuteTapAsync(client!, button, durationMs, cancellationToken)
            .ConfigureAwait(false);
      }
      return;
    }

    if (invocation.Phase == TriggerPhase.Pressed) {
      lock (_stateLock) {
        _pressedButtons.Add(button);
      }
      await client!.SendButtonPressAsync(button, state: true, cancellationToken)
          .ConfigureAwait(false);
    } else if (invocation.Phase == TriggerPhase.Released) {
      lock (_stateLock) {
        _pressedButtons.Remove(button);
      }
      await client!.SendButtonPressAsync(button, state: false, cancellationToken)
          .ConfigureAwait(false);
    }
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    Task[] pendingTaps;
    ITs6Client? client;
    lock (_stateLock) {
      if (_disposed) {
        return;
      }
      _disposed = true;
      pendingTaps = [.. _activeTaps.Values];
      client = _client;
      _client = null;
    }

    await _disposeCts.CancelAsync().ConfigureAwait(false);

    if (pendingTaps.Length > 0) {
      await Task.WhenAll(pendingTaps).ConfigureAwait(false);
    }

    string[] remainingButtons;
    lock (_stateLock) {
      remainingButtons = [.. _pressedButtons];
      _pressedButtons.Clear();
    }

    if (client is not null) {
      foreach (string button in remainingButtons) {
        await client.SendButtonPressAsync(button, state: false, CancellationToken.None)
            .ConfigureAwait(false);
      }

      await client.DisposeAsync().ConfigureAwait(false);
    }

    _disposeCts.Dispose();
  }

  private async Task ExecuteTapAsync(
      ITs6Client client,
      string button,
      int durationMs,
      CancellationToken cancellationToken) {
    int clampedDurationMs = Math.Max(1, durationMs);

    lock (_stateLock) {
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
      ITs6Client client,
      string button,
      int durationMs,
      long tapId) {
    try {
      try {
        await Task.Delay(
            TimeSpan.FromMilliseconds(durationMs),
            _timeProvider,
            _disposeCts.Token).ConfigureAwait(false);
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

  private static string? GetStringParameter(JsonElement obj, string name) {
    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
          prop.Value.ValueKind == JsonValueKind.String) {
        return prop.Value.GetString();
      }
    }

    return null;
  }

  private static bool? GetBoolParameter(JsonElement obj, string name) {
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

  private static int? GetInt32Parameter(JsonElement obj, string name) {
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
