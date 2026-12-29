namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Client abstraction for communicating with the TeamSpeak 6 Remote Apps WebSocket API.
/// </summary>
internal interface ITs6Client : IAsyncDisposable {
  /// <summary>Gets whether the client is currently connected and authenticated with TS6.</summary>
  public bool IsAuthenticated { get; }

  /// <summary>Starts the background connection and automatic reconnect loop.</summary>
  public void Start();

  /// <summary>
  /// Sends a virtual <c>buttonPress</c> frame with the specified state if connected and
  /// authenticated.
  /// </summary>
  public Task SendButtonPressAsync(
      string button,
      bool state,
      CancellationToken cancellationToken);
}
