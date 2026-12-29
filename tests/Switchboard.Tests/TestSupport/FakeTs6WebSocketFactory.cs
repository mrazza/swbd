using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

internal sealed class FakeTs6WebSocketFactory : ITs6WebSocketFactory {
  private readonly Func<int, ITs6WebSocket> _create;
  private int _count;

  public FakeTs6WebSocketFactory(Func<int, ITs6WebSocket> create) {
    _create = create;
  }

  public ITs6WebSocket Create() => _create(Interlocked.Increment(ref _count));
}
