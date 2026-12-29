using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Core.Config;
using Switchboard.Core.Hotkeys;
using Switchboard.Core.Plugins;

namespace Switchboard.Core;

/// <summary>
/// Orchestrates configuration loading, plugin lifecycle, input processing, and SIGHUP reloads.
/// </summary>
public sealed class DaemonHost : IAsyncDisposable {
  private sealed record PendingReload(
      SwitchboardConfig Config,
      string ConfigDirectory,
      TaskCompletionSource AppliedSignal);

  private const int _defaultDispatchChannelCapacity = 256;
  private static readonly TimeSpan _defaultShutdownFlushTimeout = TimeSpan.FromMilliseconds(1000);

  private readonly IInputProvider _inputProvider;
  private readonly string _configPath;
  private readonly ILoggerFactory _loggerFactory;
  private readonly ILogger _logger;
  private readonly SemaphoreSlim _reloadSignal = new(0);
  private readonly Lock _reloadSignalLock = new();
  private readonly Lock _sessionLock = new();

  internal int _dispatchChannelCapacity = _defaultDispatchChannelCapacity;
  internal TimeSpan _shutdownFlushTimeout = _defaultShutdownFlushTimeout;
  internal Func<ILoggerFactory, PluginManager> _createPluginManager =
      static loggerFactory => new PluginManager(loggerFactory);
  internal Func<Task>? _beforeSessionStartHook;

  private CancellationTokenSource? _activeSessionCts;
  private PendingReload? _pendingReload;
  private bool _disposed;

  /// <summary>
  /// Initializes a new <see cref="DaemonHost"/> with the given input provider and config path.
  /// </summary>
  public DaemonHost(
      IInputProvider inputProvider,
      string? configPath = null,
      ILoggerFactory? loggerFactory = null) {
    ArgumentNullException.ThrowIfNull(inputProvider);
    _inputProvider = inputProvider;
    _configPath = XdgPaths.GetConfigFilePath(configPath);
    _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
    _logger = _loggerFactory.CreateLogger<DaemonHost>();
  }

  /// <summary>
  /// Signals the host to validate and apply updated configuration and plugins.
  /// </summary>
  public void RequestReload() {
    lock (_reloadSignalLock) {
      if (_disposed) {
        return;
      }

      _reloadSignal.Release();
    }
  }

  /// <summary>
  /// Runs the hotkey daemon loop until <paramref name="cancellationToken"/> is canceled.
  /// </summary>
  public async Task RunAsync(CancellationToken cancellationToken) {
    (SwitchboardConfig currentConfig, string configDirectory) = LoadAndValidateConfig();

    using var hostCts =
        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    Task reloadMonitorTask = RunReloadMonitorAsync(hostCts.Token);

    try {
      while (!cancellationToken.IsCancellationRequested) {
        if (_beforeSessionStartHook is not null) {
          await _beforeSessionStartHook().ConfigureAwait(false);
        }

        PendingReload? preLoadReload = TryTakePendingReload();
        if (preLoadReload is not null) {
          currentConfig = preLoadReload.Config;
          configDirectory = preLoadReload.ConfigDirectory;
          preLoadReload.AppliedSignal.TrySetResult();
          Log.ReloadingConfigAndPlugins(_logger);
          continue;
        }

        PluginManager pluginManager = _createPluginManager(_loggerFactory);
        try {
          await pluginManager.LoadPluginsAsync(currentConfig, configDirectory, cancellationToken)
              .ConfigureAwait(false);
        } catch {
          await pluginManager.UnloadAllAsync().ConfigureAwait(false);
          throw;
        }

        var engine = new HotkeyEngine(currentConfig.Bindings);
        IReadOnlyList<SwallowRule> swallowRules = engine.GetSwallowRules();

        var channel = Channel.CreateBounded<DispatchedAction>(
            new BoundedChannelOptions(_dispatchChannelCapacity) {
              SingleReader = true,
              SingleWriter = false,
              FullMode = BoundedChannelFullMode.Wait,
            });
        var priorityReleaseQueue = new ConcurrentQueue<DispatchedAction>();

        using var sessionCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        PendingReload? immediateReload = null;
        lock (_sessionLock) {
          if (_pendingReload is not null) {
            immediateReload = _pendingReload;
            _pendingReload = null;
          } else {
            _activeSessionCts = sessionCts;
          }
        }

        if (immediateReload is not null) {
          await pluginManager.UnloadAllAsync().ConfigureAwait(false);
          currentConfig = immediateReload.Config;
          configDirectory = immediateReload.ConfigDirectory;
          immediateReload.AppliedSignal.TrySetResult();
          Log.ReloadingConfigAndPlugins(_logger);
          continue;
        }

        Task workerTask = RunDispatchWorkerAsync(
            channel,
            priorityReleaseQueue,
            pluginManager);

        void EnqueueAction(DispatchedAction action) {
          if (channel.Writer.TryWrite(action)) {
            return;
          }

          if (action.Invocation.Phase == TriggerPhase.Released &&
              !channel.Reader.Completion.IsCompleted) {
            priorityReleaseQueue.Enqueue(action);
            Log.DispatchChannelFullQueuedRelease(_logger, action.Invocation.BindingId);
            return;
          }

          Log.DispatchChannelFullDroppedAction(
              _logger,
              action.Invocation.Phase,
              action.Invocation.BindingId);
        }

        try {
          Log.SwitchboardActive(_logger, currentConfig.Bindings.Count, swallowRules.Count);

          await _inputProvider.RunAsync(
              swallowRules,
              (in InputEvent ev) => engine.ProcessEvent(in ev, EnqueueAction),
              sessionCts.Token).ConfigureAwait(false);
        } catch (OperationCanceledException) when (sessionCts.IsCancellationRequested) {
          // Expected on shutdown or reload.
        } finally {
          lock (_sessionLock) {
            _activeSessionCts = null;
          }

          engine.ReleaseAllActive(EnqueueAction);
          channel.Writer.TryComplete();

          try {
            await workerTask.WaitAsync(_shutdownFlushTimeout, CancellationToken.None)
                .ConfigureAwait(false);
          } catch (TimeoutException) {
            Log.TimedOutFlushingPluginActions(_logger);
          }

          await pluginManager.UnloadAllAsync().ConfigureAwait(false);
        }

        if (cancellationToken.IsCancellationRequested) {
          break;
        }

        PendingReload? nextReload = TryTakePendingReload();

        if (nextReload is not null) {
          currentConfig = nextReload.Config;
          configDirectory = nextReload.ConfigDirectory;
          nextReload.AppliedSignal.TrySetResult();
          Log.ReloadingConfigAndPlugins(_logger);
          continue;
        }

        // Input provider exited without cancellation or pending reload.
        break;
      }
    } finally {
      lock (_sessionLock) {
        _pendingReload?.AppliedSignal.TrySetCanceled(CancellationToken.None);
        _pendingReload = null;
      }

      await hostCts.CancelAsync().ConfigureAwait(false);
      try {
        await reloadMonitorTask.ConfigureAwait(false);
      } catch (OperationCanceledException) {
        // Expected on shutdown.
      }
    }
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    lock (_reloadSignalLock) {
      if (_disposed) {
        return;
      }

      _disposed = true;
      _reloadSignal.Dispose();
    }

    await _inputProvider.DisposeAsync().ConfigureAwait(false);
  }

  private PendingReload? TryTakePendingReload() {
    lock (_sessionLock) {
      PendingReload? pending = _pendingReload;
      _pendingReload = null;
      return pending;
    }
  }

  private (SwitchboardConfig Config, string ConfigDirectory) LoadAndValidateConfig() {
    Log.LoadingConfig(_logger, _configPath);
    SwitchboardConfig config = ConfigLoader.LoadFromFile(_configPath);
    string configDirectory = XdgPaths.GetConfigDirectory(_configPath);

    IReadOnlySet<string> availablePlugins = PluginManager.DiscoverAvailablePluginIds(
        config,
        configDirectory,
        _logger);

    ValidationResult validation = ConfigValidator.Validate(config, availablePlugins);
    foreach (string warning in validation.Warnings) {
      Log.ConfigValidationWarning(_logger, warning);
    }

    if (!validation.IsValid) {
      foreach (string error in validation.Errors) {
        Log.ConfigValidationError(_logger, error);
      }

      throw new InvalidOperationException(
          $"Configuration validation failed with {validation.Errors.Count} error(s).");
    }

    return (config, configDirectory);
  }

  private async Task RunReloadMonitorAsync(CancellationToken cancellationToken) {
    while (!cancellationToken.IsCancellationRequested) {
      await _reloadSignal.WaitAsync(cancellationToken).ConfigureAwait(false);

      // Coalesce burst reload signals.
      while (_reloadSignal.Wait(0, CancellationToken.None)) {
      }

      Log.ReloadRequestedValidating(_logger, _configPath);

      SwitchboardConfig candidateConfig;
      string configDirectory;
      try {
        candidateConfig = ConfigLoader.LoadFromFile(_configPath);
        configDirectory = XdgPaths.GetConfigDirectory(_configPath);

        IReadOnlySet<string> availablePlugins = PluginManager.DiscoverAvailablePluginIds(
            candidateConfig,
            configDirectory,
            _logger);

        ValidationResult validation = ConfigValidator.Validate(candidateConfig, availablePlugins);
        foreach (string warning in validation.Warnings) {
          Log.ConfigValidationWarning(_logger, warning);
        }

        if (!validation.IsValid) {
          foreach (string error in validation.Errors) {
            Log.ReloadValidationError(_logger, error);
          }

          Log.ReloadAborted(_logger);
          continue;
        }
      } catch (Exception ex) {
        Log.FailedToLoadCandidateConfig(_logger, ex);
        continue;
      }

      TaskCompletionSource appliedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

      lock (_sessionLock) {
        _pendingReload = new PendingReload(candidateConfig, configDirectory, appliedSignal);
        _activeSessionCts?.Cancel();
      }

      await appliedSignal.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
  }

  private async Task RunDispatchWorkerAsync(
      Channel<DispatchedAction> channel,
      ConcurrentQueue<DispatchedAction> priorityReleaseQueue,
      PluginManager pluginManager) {
    while (true) {
      await DrainPriorityQueueAsync(priorityReleaseQueue, pluginManager).ConfigureAwait(false);

      bool hasMore = await channel.Reader.WaitToReadAsync().ConfigureAwait(false);
      await DrainPriorityQueueAsync(priorityReleaseQueue, pluginManager).ConfigureAwait(false);

      if (!hasMore) {
        break;
      }

      while (channel.Reader.TryRead(out DispatchedAction? action)) {
        await DrainPriorityQueueAsync(priorityReleaseQueue, pluginManager).ConfigureAwait(false);
        await DispatchSingleAsync(action, pluginManager).ConfigureAwait(false);
      }
    }

    await DrainPriorityQueueAsync(priorityReleaseQueue, pluginManager).ConfigureAwait(false);
  }

  private async Task DrainPriorityQueueAsync(
      ConcurrentQueue<DispatchedAction> priorityReleaseQueue,
      PluginManager pluginManager) {
    while (priorityReleaseQueue.TryDequeue(out DispatchedAction? priorityAction)) {
      await DispatchSingleAsync(priorityAction, pluginManager).ConfigureAwait(false);
    }
  }

  private async Task DispatchSingleAsync(DispatchedAction action, PluginManager pluginManager) {
    if (!pluginManager.TryGetPlugin(action.PluginId, out IHotkeyPlugin? plugin)) {
      Log.PluginNotLoaded(_logger, action.PluginId, action.Invocation.BindingId);
      return;
    }

    try {
      await plugin.ExecuteAsync(action.Invocation, CancellationToken.None).ConfigureAwait(false);
    } catch (Exception ex) {
      Log.PluginExecutionFailed(
          _logger,
          ex,
          action.PluginId,
          action.Invocation.Action,
          action.Invocation.BindingId);
    }
  }
}
