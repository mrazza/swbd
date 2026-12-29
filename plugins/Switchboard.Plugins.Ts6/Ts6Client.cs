using System.Globalization;
using System.Net.WebSockets;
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
  private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connectWebSocketAsync;
  private readonly TimeProvider _timeProvider;
  private readonly SemaphoreSlim _sendLock = new(1, 1);
  private readonly CancellationTokenSource _cts = new();
  private readonly TaskCompletionSource _sendsDrained =
      new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>Gets whether the client is currently connected and authenticated with TS6.</summary>
  public bool IsAuthenticated => _authenticated;

  private WebSocket? _socket;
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
          ConnectWebSocketAsync,
          TimeProvider.System) {
  }

  /// <summary>
  /// Initializes a new <see cref="Ts6Client"/> with custom WebSocket and time dependencies.
  /// </summary>
  internal Ts6Client(
      Ts6Config config,
      string stateDirectory,
      ILogger logger,
      Func<Uri, CancellationToken, Task<WebSocket>> connectWebSocketAsync,
      TimeProvider timeProvider) {
    _config = config;
    _authFilePath = Path.Combine(stateDirectory, "auth.json");
    _logger = logger;
    _connectWebSocketAsync = connectWebSocketAsync;
    _timeProvider = timeProvider;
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

      WebSocket? socket = Volatile.Read(ref _socket);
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
            payloadBytes.AsMemory(),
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

    WebSocket? socket = Interlocked.Exchange(ref _socket, null);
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

  /// <summary>
  /// Loads the cached TS6 API key from disk, or returns an empty string if unavailable.
  /// </summary>
  internal string LoadApiKey() {
    try {
      if (!File.Exists(_authFilePath)) {
        return string.Empty;
      }

      string json = File.ReadAllText(_authFilePath);
      AuthFileData? data = JsonSerializer.Deserialize<AuthFileData>(json, _jsonOptions);
      return string.IsNullOrWhiteSpace(data?.ApiKey) ? string.Empty : data.ApiKey;
    } catch (Exception ex) when (
        ex is IOException or UnauthorizedAccessException or JsonException) {
      Log.FailedToReadAuthFile(_logger, _authFilePath, ex.Message);
      return string.Empty;
    }
  }

  /// <summary>
  /// Persists the TS6 API key to the local auth file with owner-only permissions on Unix.
  /// </summary>
  internal void SaveApiKey(string apiKey) {
    try {
      string? dir = Path.GetDirectoryName(_authFilePath);
      if (!string.IsNullOrEmpty(dir)) {
        Directory.CreateDirectory(dir);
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

      if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
      }

      using (var stream = new FileStream(_authFilePath, options))
      using (var writer = new StreamWriter(
          stream,
          new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))) {
        writer.Write(json);
      }

      if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
        File.SetUnixFileMode(
            _authFilePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      Log.FailedToPersistAuthFile(_logger, _authFilePath, ex.Message);
    }
  }

  /// <summary>
  /// Deletes the cached TS6 auth file from disk if it exists.
  /// </summary>
  internal void DeleteApiKeyFile() {
    try {
      if (File.Exists(_authFilePath)) {
        File.Delete(_authFilePath);
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      Log.FailedToRemoveAuthFile(_logger, _authFilePath, ex.Message);
    }
  }

  private async Task RunLoopAsync(CancellationToken cancellationToken) {
    Uri uri = new UriBuilder("ws", _config.Host, _config.Port).Uri;
    int delayMs = _config.ReconnectInitialDelayMs;

    while (!cancellationToken.IsCancellationRequested) {
      bool retryImmediately = false;

      try {
        (bool wasAuthenticated, bool clearedStaleKey) =
            await ConnectAndRunSessionAsync(uri, cancellationToken).ConfigureAwait(false);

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

  private async Task<(bool WasAuthenticated, bool ClearedStaleKey)> ConnectAndRunSessionAsync(
      Uri uri,
      CancellationToken cancellationToken) {
    Log.ConnectingToTs6(_logger, uri);
    using WebSocket socket =
        await _connectWebSocketAsync(uri, cancellationToken).ConfigureAwait(false);

    Volatile.Write(ref _socket, socket);
    try {
      string currentApiKey = Volatile.Read(ref _apiKey);
      bool usedCachedKey = !string.IsNullOrEmpty(currentApiKey);

      await SendAuthAsync(socket, currentApiKey, cancellationToken).ConfigureAwait(false);

      return await ReceiveLoopAsync(socket, usedCachedKey, cancellationToken)
          .ConfigureAwait(false);
    } finally {
      _authenticated = false;
      Interlocked.CompareExchange(ref _socket, null, socket);
    }
  }

  private async Task SendAuthAsync(
      WebSocket ws,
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
          bytes.AsMemory(),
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
      WebSocket ws,
      bool usedCachedKey,
      CancellationToken cancellationToken) {
    byte[] buffer = new byte[4096];
    using var messageBuffer = new MemoryStream();
    bool wasAuthenticated = false;

    while (!cancellationToken.IsCancellationRequested && ws.State == WebSocketState.Open) {
      WebSocketReceiveResult result =
          await ws.ReceiveAsync(
              new ArraySegment<byte>(buffer),
              cancellationToken).ConfigureAwait(false);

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

  private static async Task<WebSocket> ConnectWebSocketAsync(
      Uri uri,
      CancellationToken cancellationToken) {
    var socket = new ClientWebSocket();
    try {
      await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
      return socket;
    } catch {
      socket.Dispose();
      throw;
    }
  }
}
