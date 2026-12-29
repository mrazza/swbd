using System.Net.WebSockets;

namespace Switchboard.Plugins.Ts6;

internal interface ITs6WebSocket : IDisposable {
  public WebSocketState State { get; }

  public Task ConnectAsync(Uri uri, CancellationToken cancellationToken);

  public ValueTask SendAsync(
      ReadOnlyMemory<byte> buffer,
      WebSocketMessageType messageType,
      bool endOfMessage,
      CancellationToken cancellationToken);

  public Task<WebSocketReceiveResult> ReceiveAsync(
      ArraySegment<byte> buffer,
      CancellationToken cancellationToken);

  public Task CloseAsync(
      WebSocketCloseStatus closeStatus,
      string? statusDescription,
      CancellationToken cancellationToken);

  public Task CloseOutputAsync(
      WebSocketCloseStatus closeStatus,
      string? statusDescription,
      CancellationToken cancellationToken);
}
