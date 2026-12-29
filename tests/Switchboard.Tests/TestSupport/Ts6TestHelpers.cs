using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

internal sealed class ManualTimeProvider : TimeProvider {
  private sealed class ManualTimer : ITimer {
    private readonly TimerCallback _callback;
    private readonly object? _state;
    private int _firedOrDisposed;

    public TimeSpan DueTime { get; }

    public ManualTimer(TimerCallback callback, object? state, TimeSpan dueTime) {
      _callback = callback;
      _state = state;
      DueTime = dueTime;
    }

    public bool TryFire() {
      if (Interlocked.Exchange(ref _firedOrDisposed, 1) != 0) {
        return false;
      }

      _callback(_state);
      return true;
    }

    public bool Change(TimeSpan dueTime, TimeSpan period) => true;

    public void Dispose() => Interlocked.Exchange(ref _firedOrDisposed, 1);

    public ValueTask DisposeAsync() {
      Dispose();
      return ValueTask.CompletedTask;
    }
  }

  private readonly bool _completeSynchronously;
  private readonly Lock _waitLock = new();
  private readonly List<(int TargetCount, TaskCompletionSource Tcs)> _waiters = [];
  private readonly ConcurrentQueue<ManualTimer> _pendingTimers = new();
  private readonly ConcurrentQueue<TimeSpan> _requestedDelays = new();

  public IReadOnlyList<TimeSpan> RequestedDelays => [.. _requestedDelays];

  public ManualTimeProvider(bool completeSynchronously = false) {
    _completeSynchronously = completeSynchronously;
  }

  public override ITimer CreateTimer(
      TimerCallback callback,
      object? state,
      TimeSpan dueTime,
      TimeSpan period) {
    _requestedDelays.Enqueue(dueTime);
    var timer = new ManualTimer(callback, state, dueTime);
    if (_completeSynchronously) {
      timer.TryFire();
    } else {
      _pendingTimers.Enqueue(timer);
    }

    int count = _requestedDelays.Count;
    lock (_waitLock) {
      for (int i = _waiters.Count - 1; i >= 0; i--) {
        if (count >= _waiters[i].TargetCount) {
          _waiters[i].Tcs.TrySetResult();
          _waiters.RemoveAt(i);
        }
      }
    }

    return timer;
  }

  public Task WaitForTimersAsync(int expectedCount, TimeSpan timeout) {
    TaskCompletionSource tcs;
    lock (_waitLock) {
      if (_requestedDelays.Count >= expectedCount) {
        return Task.CompletedTask;
      }

      tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      _waiters.Add((expectedCount, tcs));
    }

    return tcs.Task.WaitAsync(timeout);
  }

  public int FireAllPending() {
    int fired = 0;
    while (_pendingTimers.TryDequeue(out ManualTimer? timer)) {
      if (timer.TryFire()) {
        fired++;
      }
    }

    return fired;
  }

  public bool FireNextPending() {
    while (_pendingTimers.TryDequeue(out ManualTimer? timer)) {
      if (timer.TryFire()) {
        return true;
      }
    }

    return false;
  }
}

internal sealed class FakeTs6Client : ITs6Client {
  public bool IsAuthenticated { get; set; } = true;

  public bool Started { get; private set; }

  public bool Disposed { get; private set; }

  public List<(string Button, bool State)> SentPresses { get; } = [];

  public Func<string, bool, CancellationToken, Task>? OnSendButtonPress { get; set; }

  public void Start() => Started = true;

  public async Task SendButtonPressAsync(
      string button,
      bool state,
      CancellationToken cancellationToken) {
    SentPresses.Add((button, state));
    if (OnSendButtonPress is not null) {
      await OnSendButtonPress(button, state, cancellationToken);
    }
  }

  public ValueTask DisposeAsync() {
    Disposed = true;
    return ValueTask.CompletedTask;
  }
}

internal sealed class FakeTs6FileSystem : ITs6FileSystem {
  private sealed class TrackingMemoryStream : MemoryStream {
    private readonly Action<byte[]> _onClose;
    private bool _committed;

    public TrackingMemoryStream(Action<byte[]> onClose) {
      _onClose = onClose;
    }

    protected override void Dispose(bool disposing) {
      if (disposing && !_committed) {
        _committed = true;
        _onClose(ToArray());
      }

      base.Dispose(disposing);
    }
  }

  public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

  public List<string> CreatedDirectories { get; } = [];

  public Dictionary<string, UnixFileMode> UnixModes { get; } = new(StringComparer.Ordinal);

  public Func<string, string>? OnReadAllText { get; set; }

  public Func<string, FileStreamOptions, Stream>? OnOpenWrite { get; set; }

  public Action<string>? OnDelete { get; set; }

  public bool Exists(string path) => Files.ContainsKey(path);

  public string ReadAllText(string path) {
    if (OnReadAllText is not null) {
      return OnReadAllText(path);
    }

    return Files[path];
  }

  public void CreateDirectory(string path) => CreatedDirectories.Add(path);

  public Stream OpenWrite(string path, FileStreamOptions options) {
    if (OnOpenWrite is not null) {
      return OnOpenWrite(path, options);
    }

    return new TrackingMemoryStream(bytes => Files[path] = Encoding.UTF8.GetString(bytes));
  }

  public void SetUnixFileMode(string path, UnixFileMode mode) => UnixModes[path] = mode;

  public void Delete(string path) {
    if (OnDelete is not null) {
      OnDelete(path);
      return;
    }

    Files.Remove(path);
  }
}

internal sealed class FakeTs6WebSocket : ITs6WebSocket {
  private sealed record ReceiveStep(
      byte[]? Data,
      WebSocketMessageType MessageType,
      bool EndOfMessage,
      WebSocketState? NextState,
      Exception? Exception);

  private readonly ConcurrentQueue<ReceiveStep> _receiveQueue = new();
  private readonly SemaphoreSlim _receiveAvailable = new(0);
  private readonly ConcurrentQueue<string> _sentMessages = new();
  private readonly SemaphoreSlim _sentSignal = new(0);

  public WebSocketState State { get; set; } = WebSocketState.None;

  public int CloseCount { get; private set; }

  public int CloseOutputCount { get; private set; }

  public int DisposeCount { get; private set; }

  public IReadOnlyList<string> SentMessages => [.. _sentMessages];

  public Func<Uri, CancellationToken, Task>? OnConnect { get; set; }

  public Func<ReadOnlyMemory<byte>, WebSocketMessageType, bool, CancellationToken, ValueTask>?
      OnSend { get; set; }

  public Func<ArraySegment<byte>, CancellationToken, Task<WebSocketReceiveResult>>?
      OnReceive { get; set; }

  public Func<WebSocketCloseStatus, string?, CancellationToken, Task>? OnClose { get; set; }

  public void EnqueueText(string text, bool endOfMessage = true, WebSocketState? nextState = null) {
    _receiveQueue.Enqueue(new ReceiveStep(
        Encoding.UTF8.GetBytes(text),
        WebSocketMessageType.Text,
        endOfMessage,
        nextState,
        null));
    _receiveAvailable.Release();
  }

  public void EnqueueBinary(byte[] data, bool endOfMessage = true) {
    _receiveQueue.Enqueue(new ReceiveStep(
        data,
        WebSocketMessageType.Binary,
        endOfMessage,
        null,
        null));
    _receiveAvailable.Release();
  }

  public void EnqueueClose(WebSocketState nextState = WebSocketState.CloseReceived) {
    _receiveQueue.Enqueue(new ReceiveStep(
        null,
        WebSocketMessageType.Close,
        true,
        nextState,
        null));
    _receiveAvailable.Release();
  }

  public void EnqueueReceiveException(Exception exception) {
    _receiveQueue.Enqueue(new ReceiveStep(
        null,
        WebSocketMessageType.Text,
        true,
        null,
        exception));
    _receiveAvailable.Release();
  }

  public async Task<string> WaitForSentMessageAsync(int index, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (_sentMessages.Count <= index) {
      TimeSpan remaining = deadline - DateTime.UtcNow;
      if (remaining <= TimeSpan.Zero) {
        throw new TimeoutException(
            $"Timed out waiting for sent message #{index}; count={_sentMessages.Count}.");
      }

      await _sentSignal.WaitAsync(remaining);
    }

    return _sentMessages.ElementAt(index);
  }

  public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken) {
    if (OnConnect is not null) {
      await OnConnect(uri, cancellationToken);
      return;
    }

    cancellationToken.ThrowIfCancellationRequested();
    State = WebSocketState.Open;
  }

  public async ValueTask SendAsync(
      ReadOnlyMemory<byte> buffer,
      WebSocketMessageType messageType,
      bool endOfMessage,
      CancellationToken cancellationToken) {
    if (OnSend is not null) {
      await OnSend(buffer, messageType, endOfMessage, cancellationToken);
      return;
    }

    cancellationToken.ThrowIfCancellationRequested();
    _sentMessages.Enqueue(Encoding.UTF8.GetString(buffer.Span));
    _sentSignal.Release();
  }

  public async Task<WebSocketReceiveResult> ReceiveAsync(
      ArraySegment<byte> buffer,
      CancellationToken cancellationToken) {
    if (OnReceive is not null) {
      return await OnReceive(buffer, cancellationToken);
    }

    await _receiveAvailable.WaitAsync(cancellationToken);
    if (!_receiveQueue.TryDequeue(out ReceiveStep? step)) {
      throw new InvalidOperationException("Receive queue unexpectedly empty.");
    }

    if (step.Exception is not null) {
      throw step.Exception;
    }

    if (step.NextState is WebSocketState nextState) {
      State = nextState;
    }

    if (step.MessageType == WebSocketMessageType.Close) {
      return new WebSocketReceiveResult(
          0,
          WebSocketMessageType.Close,
          true,
          WebSocketCloseStatus.NormalClosure,
          string.Empty);
    }

    byte[] payload = step.Data ?? [];
    Array.Copy(payload, 0, buffer.Array!, buffer.Offset, payload.Length);
    return new WebSocketReceiveResult(payload.Length, step.MessageType, step.EndOfMessage);
  }

  public async Task CloseAsync(
      WebSocketCloseStatus closeStatus,
      string? statusDescription,
      CancellationToken cancellationToken) {
    CloseCount++;
    if (OnClose is not null) {
      await OnClose(closeStatus, statusDescription, cancellationToken);
      return;
    }

    State = WebSocketState.Closed;
  }

  public Task CloseOutputAsync(
      WebSocketCloseStatus closeStatus,
      string? statusDescription,
      CancellationToken cancellationToken) {
    CloseOutputCount++;
    State = WebSocketState.Closed;
    return Task.CompletedTask;
  }

  public void Dispose() {
    DisposeCount++;
    if (State == WebSocketState.Open) {
      State = WebSocketState.Closed;
    }
  }
}

internal sealed class FakeTs6WebSocketFactory : ITs6WebSocketFactory {
  private readonly Func<int, ITs6WebSocket> _create;
  private int _count;

  public FakeTs6WebSocketFactory(Func<int, ITs6WebSocket> create) {
    _create = create;
  }

  public ITs6WebSocket Create() => _create(Interlocked.Increment(ref _count));
}

/// <summary>
/// Strictly hermetic in-process RFC 6455 loopback WebSocket server bound atomically to
/// <c>127.0.0.1:0</c> with zero port-selection TOCTOU race.
/// </summary>
internal sealed class LoopbackWebSocketServer : IAsyncDisposable {
  private const string _wsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

  private readonly Func<JsonElement, int, string> _authResponder;
  private readonly TcpListener _listener;
  private readonly CancellationTokenSource _cts = new();
  private readonly ConcurrentQueue<string> _messages = new();
  private readonly SemaphoreSlim _messageSignal = new(0);
  private readonly Lock _socketLock = new();

  public int Port { get; }

  private Task? _acceptTask;
  private WebSocket? _currentSocket;
  private int _connectionCount;

  public LoopbackWebSocketServer(Func<JsonElement, int, string> authResponder) {
    _authResponder = authResponder;
    _listener = new TcpListener(IPAddress.Loopback, 0);
    _listener.Start();
    Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
  }

  public void Start() => _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));

  public async Task CloseCurrentClientAsync() {
    WebSocket? ws;
    lock (_socketLock) {
      ws = _currentSocket;
    }

    if (ws is not null && ws.State == WebSocketState.Open) {
      try {
        await ws.CloseAsync(
            WebSocketCloseStatus.NormalClosure,
            "Server dropped connection",
            CancellationToken.None);
      } catch (WebSocketException) {
        // Ignore close races.
      }
    }
  }

  public async Task<JsonDocument> WaitForMessageAsync(
      Func<JsonDocument, bool> predicate,
      TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    List<string> deferred = [];

    try {
      while (DateTime.UtcNow < deadline) {
        while (_messages.TryDequeue(out string? raw)) {
          var doc = JsonDocument.Parse(raw);
          if (predicate(doc)) {
            return doc;
          }

          doc.Dispose();
          deferred.Add(raw);
        }

        TimeSpan remaining = deadline - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero) {
          break;
        }

        await _messageSignal.WaitAsync(remaining);
      }
    } finally {
      foreach (string msg in deferred) {
        _messages.Enqueue(msg);
      }
    }

    throw new TimeoutException("Expected WebSocket message was not received in time.");
  }

  public async ValueTask DisposeAsync() {
    await _cts.CancelAsync();
    _listener.Stop();

    if (_acceptTask is not null) {
      try {
        await _acceptTask;
      } catch (OperationCanceledException) {
        // Expected on shutdown.
      }
    }

    _listener.Dispose();
    _cts.Dispose();
    _messageSignal.Dispose();
  }

  private async Task AcceptLoopAsync(CancellationToken ct) {
    while (!ct.IsCancellationRequested) {
      TcpClient tcpClient;
      try {
        tcpClient = await _listener.AcceptTcpClientAsync(ct);
      } catch (OperationCanceledException) {
        break;
      } catch (SocketException) {
        break;
      } catch (ObjectDisposedException) {
        break;
      }

      int connIndex = Interlocked.Increment(ref _connectionCount);
      _ = HandleTcpClientAsync(tcpClient, connIndex, ct);
    }
  }

  private async Task HandleTcpClientAsync(
      TcpClient tcpClient,
      int connIndex,
      CancellationToken ct) {
    using (tcpClient) {
      NetworkStream stream = tcpClient.GetStream();
      string? wsKey = await ReadWebSocketKeyAsync(stream, ct);
      if (wsKey is null) {
        return;
      }

      string acceptKey = ComputeWebSocketAcceptKey(wsKey);
      string response =
          "HTTP/1.1 101 Switching Protocols\r\n" +
          "Upgrade: websocket\r\n" +
          "Connection: Upgrade\r\n" +
          $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
      await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
      await stream.FlushAsync(ct);

      using var ws = WebSocket.CreateFromStream(
          stream,
          isServer: true,
          subProtocol: null,
          keepAliveInterval: Timeout.InfiniteTimeSpan);
      await HandleClientAsync(ws, connIndex, ct);
    }
  }

  private async Task HandleClientAsync(WebSocket ws, int connIndex, CancellationToken ct) {
    lock (_socketLock) {
      _currentSocket = ws;
    }

    byte[] buffer = new byte[4096];
    using var ms = new MemoryStream();

    try {
      while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open) {
        WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, ct);
        if (result.MessageType == WebSocketMessageType.Close) {
          if (ws.State == WebSocketState.CloseReceived) {
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, ct);
          }
          break;
        }

        ms.Write(buffer, 0, result.Count);
        if (!result.EndOfMessage) {
          continue;
        }

        string json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        ms.SetLength(0);

        _messages.Enqueue(json);
        _messageSignal.Release();

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("type", out JsonElement typeProp) &&
            string.Equals(typeProp.GetString(), "auth", StringComparison.OrdinalIgnoreCase)) {
          string reply = _authResponder(doc.RootElement, connIndex);
          byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
          await ws.SendAsync(replyBytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
      }
    } catch (OperationCanceledException) {
      // Expected on shutdown.
    } catch (WebSocketException) {
      // Client closed connection.
    } catch (IOException) {
      // Client disconnected.
    } finally {
      lock (_socketLock) {
        if (ReferenceEquals(_currentSocket, ws)) {
          _currentSocket = null;
        }
      }
    }
  }

  private static async Task<string?> ReadWebSocketKeyAsync(
      NetworkStream stream,
      CancellationToken ct) {
    byte[] buf = new byte[4096];
    int total = 0;
    while (total < buf.Length) {
      int read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct);
      if (read == 0) {
        return null;
      }

      total += read;
      string text = Encoding.ASCII.GetString(buf, 0, total);
      int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
      if (headerEnd >= 0) {
        foreach (string line in text[..headerEnd].Split("\r\n")) {
          if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)) {
            return line["Sec-WebSocket-Key:".Length..].Trim();
          }
        }
        return null;
      }
    }

    return null;
  }

  [SuppressMessage(
      "Security",
      "CA5350:Do Not Use Weak Cryptographic Algorithms",
      Justification = "RFC 6455 WebSocket opening handshake requires SHA-1.")]
  private static string ComputeWebSocketAcceptKey(string key) =>
      Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + _wsGuid)));
}
