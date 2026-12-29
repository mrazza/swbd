namespace Switchboard.Plugins.Ts6;

internal interface ITs6Client : IAsyncDisposable {
  public bool IsAuthenticated { get; }

  public void Start();

  public Task SendButtonPressAsync(
      string button,
      bool state,
      CancellationToken cancellationToken);
}
