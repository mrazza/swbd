using System.Collections.Concurrent;

namespace Switchboard.Tests;

internal sealed class ManualTimeProvider : TimeProvider {
  private sealed class ManualTimer : ITimer {
    private readonly TimerCallback _callback;
    private readonly object? _state;

    public TimeSpan DueTime { get; }

    private int _firedOrDisposed;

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
