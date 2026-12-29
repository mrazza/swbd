using System.Net.WebSockets;

namespace Switchboard.Plugins.Ts6;

internal sealed class ClientWebSocketFactory : ITs6WebSocketFactory {
  private sealed class ClientWebSocketAdapter(ClientWebSocket socket) : ITs6WebSocket {
    public WebSocketState State => socket.State;

    public Task ConnectAsync(Uri uri, CancellationToken cancellationToken) =>
        socket.ConnectAsync(uri, cancellationToken);

    public ValueTask SendAsync(
        ReadOnlyMemory<byte> buffer,
        WebSocketMessageType messageType,
        bool endOfMessage,
        CancellationToken cancellationToken) =>
        socket.SendAsync(buffer, messageType, endOfMessage, cancellationToken);

    public Task<WebSocketReceiveResult> ReceiveAsync(
        ArraySegment<byte> buffer,
        CancellationToken cancellationToken) =>
        socket.ReceiveAsync(buffer, cancellationToken);

    public Task CloseAsync(
        WebSocketCloseStatus closeStatus,
        string? statusDescription,
        CancellationToken cancellationToken) =>
        socket.CloseAsync(closeStatus, statusDescription, cancellationToken);

    public Task CloseOutputAsync(
        WebSocketCloseStatus closeStatus,
        string? statusDescription,
        CancellationToken cancellationToken) =>
        socket.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

    public void Dispose() => socket.Dispose();
  }

  public static ClientWebSocketFactory Instance { get; } = new();

  public ITs6WebSocket Create() => new ClientWebSocketAdapter(new ClientWebSocket());
}
