using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Switchboard.Plugins.Ts6.Protocol;

namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Resilient WebSocket client for the local TeamSpeak 6 Remote Apps API.
/// </summary>
public sealed class Ts6Client : ITs6Client {
  private sealed class AuthFileData {
    [JsonPropertyName("apiKey")]
    public string ApiKey { get; init; } = string.Empty;
  }

  private static readonly JsonSerializerOptions _jsonOptions = new() {
    PropertyNameCaseInsensitive = true,
  };

  private readonly Ts6Config _config;
  private readonly string _authFilePath;
  private readonly ILogger _logger;
  private readonly ITs6WebSocketFactory _webSocketFactory;
  private readonly ITs6FileSystem _fileSystem;
  private readonly TimeProvider _timeProvider;
  [SupportedOSPlatformGuard("linux")]
  [SupportedOSPlatformGuard("macos")]
  [SupportedOSPlatformGuard("freebsd")]
  private readonly bool _applyUnixFileMode;
  private readonly SemaphoreSlim _sendLock = new(1, 1);
  private readonly CancellationTokenSource _cts = new();
  private readonly TaskCompletionSource _sendsDrained =
      new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>Gets whether the client is currently connected and authenticated with TS6.</summary>
  public bool IsAuthenticated => _authenticated;

  private ITs6WebSocket? _socket;
  private Task? _loopTask;
  private string _apiKey = string.Empty;
  private volatile bool _authenticated;
  private int _disposed;
  private int _inFlightSends;

  /// <summary>
  /// Initializes a new <see cref="Ts6Client"/> using <paramref name="stateDirectory"/> for API
  /// key persistence.
  /// </summary>
  public Ts6Client(Ts6Config config, string stateDirectory, ILogger logger)
      : this(
          config,
          stateDirectory,
          logger,
          ClientWebSocketFactory.Instance,
          SystemTs6FileSystem.Instance,
          TimeProvider.System,
          OperatingSystem.IsLinux() | OperatingSystem.IsMacOS() | OperatingSystem.IsFreeBSD()) {
  }

  internal Ts6Client(
      Ts6Config config,
      string stateDirectory,
      ILogger logger,
      ITs6WebSocketFactory webSocketFactory,
      ITs6FileSystem fileSystem,
      TimeProvider timeProvider,
      bool applyUnixFileMode) {
    _config = config;
    _authFilePath = Path.Combine(stateDirectory, "auth.json");
    _logger = logger;
    _webSocketFactory = webSocketFactory;
    _fileSystem = fileSystem;
    _timeProvider = timeProvider;
    _applyUnixFileMode = applyUnixFileMode;
    _apiKey = LoadApiKey();
  }

  /// <summary>
  /// Starts the background WebSocket connection and automatic reconnect loop.
  /// </summary>
  public void Start() {
    if (Volatile.Read(ref _disposed) != 0 || _loopTask is not null) {
      return;
    }

    _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
  }

  /// <summary>
  /// Sends a virtual <c>buttonPress</c> frame with the specified state if connected and
  /// authenticated.
  /// </summary>
  public async Task SendButtonPressAsync(
      string button,
      bool state,
      CancellationToken cancellationToken) {
    Interlocked.Increment(ref _inFlightSends);
    try {
      if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(button)) {
        return;
      }

      ITs6WebSocket? socket = Volatile.Read(ref _socket);
      if (socket is null || socket.State != WebSocketState.Open || !_authenticated) {
        return;
      }

      string resolvedButton = button.Contains('.', StringComparison.Ordinal)
          ? button
          : $"{_config.AppIdentifier}.{button}";

      var message = new Ts6Request<ButtonPressPayload> {
        Type = "buttonPress",
        Payload = new ButtonPressPayload {
          Button = resolvedButton,
          State = state,
        },
      };

      byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(message, _jsonOptions);

      using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
          cancellationToken,
          _cts.Token);

      bool lockAcquired = false;
      try {
        await _sendLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        lockAcquired = true;

        socket = Volatile.Read(ref _socket);
        if (Volatile.Read(ref _disposed) != 0 ||
            socket is null ||
            socket.State != WebSocketState.Open ||
            !_authenticated) {
          return;
        }

        await socket.SendAsync(
            payloadBytes,
            WebSocketMessageType.Text,
            endOfMessage: true,
            linkedCts.Token).ConfigureAwait(false);
      } catch (OperationCanceledException) when (
          _cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
        // Client is shutting down; treat as no-op.
      } catch (Exception ex) when (
          ex is WebSocketException or ObjectDisposedException or IOException) {
        Log.ButtonPressSendFailed(_logger, resolvedButton, ex.Message);
      } finally {
        if (lockAcquired) {
          _sendLock.Release();
        }
      }
    } finally {
      if (Interlocked.Decrement(ref _inFlightSends) == 0 &&
          Volatile.Read(ref _disposed) != 0) {
        _sendsDrained.TrySetResult();
      }
    }
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    if (Interlocked.Exchange(ref _disposed, 1) != 0) {
      return;
    }

    _authenticated = false;
    await _cts.CancelAsync().ConfigureAwait(false);

    ITs6WebSocket? socket = Interlocked.Exchange(ref _socket, null);
    if (socket is not null) {
      try {
        if (socket.State == WebSocketState.Open) {
          using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
          await socket.CloseAsync(
              WebSocketCloseStatus.NormalClosure,
              "Shutting down",
              closeCts.Token).ConfigureAwait(false);
        }
      } catch (Exception ex) when (
          ex is WebSocketException or OperationCanceledException or ObjectDisposedException) {
        // Best-effort close during shutdown.
      } finally {
        socket.Dispose();
      }
    }

    if (_loopTask is not null) {
      await _loopTask.ConfigureAwait(false);
    }

    if (Volatile.Read(ref _inFlightSends) > 0) {
      await _sendsDrained.Task.ConfigureAwait(false);
    }

    _cts.Dispose();
    _sendLock.Dispose();
  }

  private async Task RunLoopAsync(CancellationToken cancellationToken) {
    Uri uri = new UriBuilder("ws", _config.Host, _config.Port).Uri;
    int delayMs = _config.ReconnectInitialDelayMs;

    while (!cancellationToken.IsCancellationRequested) {
      bool retryImmediately = false;
      ITs6WebSocket? ws = null;

      try {
        ws = _webSocketFactory.Create();
        Log.ConnectingToTs6(_logger, uri);
        await ws.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);

        Volatile.Write(ref _socket, ws);
        string currentApiKey = Volatile.Read(ref _apiKey);
        bool usedCachedKey = !string.IsNullOrEmpty(currentApiKey);

        await SendAuthAsync(ws, currentApiKey, cancellationToken).ConfigureAwait(false);

        (bool wasAuthenticated, bool clearedStaleKey) =
            await ReceiveLoopAsync(ws, usedCachedKey, cancellationToken).ConfigureAwait(false);

        if (wasAuthenticated) {
          delayMs = _config.ReconnectInitialDelayMs;
        }

        if (clearedStaleKey) {
          retryImmediately = true;
          delayMs = _config.ReconnectInitialDelayMs;
        }
      } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        break;
      } catch (Exception ex) when (
          ex is WebSocketException or IOException or HttpRequestException) {
        Log.WebSocketConnectionError(_logger, ex.Message);
      } catch (Exception ex) {
        Log.UnexpectedClientLoopError(_logger, ex);
      } finally {
        _authenticated = false;
        Interlocked.CompareExchange(ref _socket, null, ws);
        ws?.Dispose();
      }

      if (cancellationToken.IsCancellationRequested) {
        break;
      }

      if (!retryImmediately) {
        Log.ReconnectingInMs(_logger, delayMs);
        try {
          await Task.Delay(
              TimeSpan.FromMilliseconds(delayMs),
              _timeProvider,
              cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
          break;
        }

        delayMs = Math.Min(delayMs * 2, _config.ReconnectMaxDelayMs);
      }
    }
  }

  private async Task SendAuthAsync(
      ITs6WebSocket ws,
      string apiKey,
      CancellationToken cancellationToken) {
    var authRequest = new Ts6Request<AuthRequestPayload> {
      Type = "auth",
      Payload = new AuthRequestPayload {
        Identifier = _config.AppIdentifier,
        Version = _config.AppVersion,
        Name = _config.AppName,
        Description = _config.AppDescription,
        Content = new AuthContent {
          ApiKey = apiKey,
        },
      },
    };

    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(authRequest, _jsonOptions);

    bool lockAcquired = false;
    try {
      await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
      lockAcquired = true;
      await ws.SendAsync(
          bytes,
          WebSocketMessageType.Text,
          endOfMessage: true,
          cancellationToken).ConfigureAwait(false);
    } finally {
      if (lockAcquired) {
        _sendLock.Release();
      }
    }
  }

  private async Task<(bool WasAuthenticated, bool ClearedStaleKey)> ReceiveLoopAsync(
      ITs6WebSocket ws,
      bool usedCachedKey,
      CancellationToken cancellationToken) {
    byte[] buffer = new byte[4096];
    using var messageBuffer = new MemoryStream();
    bool wasAuthenticated = false;

    while (!cancellationToken.IsCancellationRequested && ws.State == WebSocketState.Open) {
      WebSocketReceiveResult result =
          await ws.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

      if (result.MessageType == WebSocketMessageType.Close) {
        if (ws.State == WebSocketState.CloseReceived) {
          await ws.CloseOutputAsync(
              WebSocketCloseStatus.NormalClosure,
              string.Empty,
              cancellationToken).ConfigureAwait(false);
        }
        break;
      }

      if (result.MessageType != WebSocketMessageType.Text) {
        if (result.EndOfMessage) {
          messageBuffer.SetLength(0);
        }
        continue;
      }

      messageBuffer.Write(buffer, 0, result.Count);
      if (!result.EndOfMessage) {
        continue;
      }

      string json = Encoding.UTF8.GetString(
          messageBuffer.GetBuffer(),
          0,
          (int)messageBuffer.Length);
      messageBuffer.SetLength(0);

      if (string.IsNullOrWhiteSpace(json)) {
        continue;
      }

      (bool handledAuthSuccess, bool shouldDisconnect, bool clearedStaleKey) =
          HandleMessage(json, usedCachedKey);

      if (handledAuthSuccess) {
        wasAuthenticated = true;
      }

      if (shouldDisconnect) {
        return (wasAuthenticated, clearedStaleKey);
      }
    }

    return (wasAuthenticated, false);
  }

  private (bool AuthSuccess, bool Disconnect, bool ClearedStaleKey) HandleMessage(
      string json,
      bool usedCachedKey) {
    try {
      Ts6MessageEnvelope? envelope = JsonSerializer.Deserialize<Ts6MessageEnvelope>(
          json,
          _jsonOptions);
      if (envelope is null ||
          !string.Equals(envelope.Type, "auth", StringComparison.OrdinalIgnoreCase)) {
        return (false, false, false);
      }

      AuthResponse response = JsonSerializer.Deserialize<AuthResponse>(json, _jsonOptions)!;
      int? statusCode = response.Status?.Code;
      string? statusMessage = response.Status?.Message;

      if (statusCode == 0) {
        string? newApiKey = response.Payload?.GetApiKey();
        if (!string.IsNullOrEmpty(newApiKey)) {
          Volatile.Write(ref _apiKey, newApiKey);
          SaveApiKey(newApiKey);
        }

        _authenticated = true;
        Log.Authenticated(_logger);
        return (true, false, false);
      }

      _authenticated = false;
      Log.AuthRejected(
          _logger,
          statusCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown",
          statusMessage ?? string.Empty);

      if (usedCachedKey) {
        Volatile.Write(ref _apiKey, string.Empty);
        DeleteApiKeyFile();
        Log.ClearedCachedApiKey(_logger);
        return (false, true, true);
      }

      return (false, true, false);
    } catch (JsonException ex) {
      Log.IgnoredInvalidJson(_logger, ex.Message);
      return (false, false, false);
    }
  }

  internal string LoadApiKey() {
    try {
      if (!_fileSystem.Exists(_authFilePath)) {
        return string.Empty;
      }

      string json = _fileSystem.ReadAllText(_authFilePath);
      AuthFileData? data = JsonSerializer.Deserialize<AuthFileData>(json, _jsonOptions);
      return string.IsNullOrWhiteSpace(data?.ApiKey) ? string.Empty : data.ApiKey;
    } catch (Exception ex) when (
        ex is IOException or UnauthorizedAccessException or JsonException) {
      Log.FailedToReadAuthFile(_logger, _authFilePath, ex.Message);
      return string.Empty;
    }
  }

  internal void SaveApiKey(string apiKey) {
    try {
      string? dir = Path.GetDirectoryName(_authFilePath);
      if (!string.IsNullOrEmpty(dir)) {
        _fileSystem.CreateDirectory(dir);
      }

      var data = new AuthFileData {
        ApiKey = apiKey,
      };
      string json = JsonSerializer.Serialize(data, _jsonOptions);

      var options = new FileStreamOptions {
        Mode = FileMode.Create,
        Access = FileAccess.Write,
        Share = FileShare.None,
      };

      if (_applyUnixFileMode) {
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
      }

      using (Stream stream = _fileSystem.OpenWrite(_authFilePath, options))
      using (var writer = new StreamWriter(
          stream,
          new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))) {
        writer.Write(json);
      }

      if (_applyUnixFileMode) {
        _fileSystem.SetUnixFileMode(
            _authFilePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      Log.FailedToPersistAuthFile(_logger, _authFilePath, ex.Message);
    }
  }

  internal void DeleteApiKeyFile() {
    try {
      if (_fileSystem.Exists(_authFilePath)) {
        _fileSystem.Delete(_authFilePath);
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      Log.FailedToRemoveAuthFile(_logger, _authFilePath, ex.Message);
    }
  }
}
