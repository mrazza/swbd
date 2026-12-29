using System.Net.WebSockets;
using System.Runtime.Versioning;

namespace Switchboard.Plugins.Ts6;

internal interface ITs6Client : IAsyncDisposable {
  public bool IsAuthenticated { get; }

  public void Start();

  public Task SendButtonPressAsync(
      string button,
      bool state,
      CancellationToken cancellationToken);
}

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

internal interface ITs6WebSocketFactory {
  public ITs6WebSocket Create();
}

internal sealed class ClientWebSocketFactory : ITs6WebSocketFactory {
  public static ClientWebSocketFactory Instance { get; } = new();

  public ITs6WebSocket Create() => new ClientWebSocketAdapter(new ClientWebSocket());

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
}

internal interface ITs6FileSystem {
  public bool Exists(string path);

  public string ReadAllText(string path);

  public void CreateDirectory(string path);

  public Stream OpenWrite(string path, FileStreamOptions options);

  [UnsupportedOSPlatform("windows")]
  public void SetUnixFileMode(string path, UnixFileMode mode);

  public void Delete(string path);
}

internal sealed class SystemTs6FileSystem : ITs6FileSystem {
  public static SystemTs6FileSystem Instance { get; } = new();

  public bool Exists(string path) => File.Exists(path);

  public string ReadAllText(string path) => File.ReadAllText(path);

  public void CreateDirectory(string path) => Directory.CreateDirectory(path);

  public Stream OpenWrite(string path, FileStreamOptions options) =>
      new FileStream(path, options);

  [UnsupportedOSPlatform("windows")]
  public void SetUnixFileMode(string path, UnixFileMode mode) =>
      File.SetUnixFileMode(path, mode);

  public void Delete(string path) => File.Delete(path);
}
