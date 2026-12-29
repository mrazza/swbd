using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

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
