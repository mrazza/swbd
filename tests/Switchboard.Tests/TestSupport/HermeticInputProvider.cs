using System.Collections.Concurrent;
using System.Threading.Channels;
using Switchboard.Abstractions;

namespace Switchboard.Tests;

internal sealed class HermeticInputProvider : IInputProvider {
  public sealed record RecordedSession(IReadOnlyList<SwallowRule> SwallowRules);

  private readonly Channel<(InputEvent Event, TaskCompletionSource<bool> Handled)> _events =
      Channel.CreateUnbounded<(InputEvent, TaskCompletionSource<bool>)>();
  private readonly ConcurrentQueue<RecordedSession> _sessions = new();
  private readonly SemaphoreSlim _sessionSignal = new(0);

  public IReadOnlyList<InputDeviceInfo> Devices { get; set; } = [];

  public Func<IReadOnlyList<SwallowRule>, InputEventHandler, CancellationToken, Task>?
      CustomRunAsync { get; set; }

  public List<RecordedSession> RecordedSessions => [.. _sessions];
  public int SessionCount => _sessions.Count;

  public IReadOnlyList<InputDeviceInfo> EnumerateDevices() => Devices;

  public async Task RunAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    _sessions.Enqueue(new RecordedSession([.. swallowRules]));
    _sessionSignal.Release();

    if (CustomRunAsync is not null) {
      await CustomRunAsync(swallowRules, onEvent, cancellationToken).ConfigureAwait(false);
      return;
    }

    while (!cancellationToken.IsCancellationRequested) {
      (InputEvent ev, TaskCompletionSource<bool> handled) =
          await _events.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
      bool swallowed = onEvent(in ev);
      handled.TrySetResult(swallowed);
    }
  }

  public async Task WaitForSessionCountAsync(int expectedCount, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (_sessions.Count < expectedCount) {
      TimeSpan remaining = deadline - DateTime.UtcNow;
      if (remaining <= TimeSpan.Zero || !await _sessionSignal.WaitAsync(remaining)) {
        break;
      }
    }

    Assert.True(
        _sessions.Count >= expectedCount,
        $"Expected at least {expectedCount} sessions, got {_sessions.Count}.");
  }

  public async Task<bool> PushEventAndWaitHandledAsync(InputEvent ev, TimeSpan timeout) {
    var handled = new TaskCompletionSource<bool>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    await _events.Writer.WriteAsync((ev, handled)).ConfigureAwait(false);
    return await handled.Task.WaitAsync(timeout).ConfigureAwait(false);
  }

  public ValueTask DisposeAsync() {
    _events.Writer.TryComplete();
    _sessionSignal.Dispose();
    return ValueTask.CompletedTask;
  }
}
