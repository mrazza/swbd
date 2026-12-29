using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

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
