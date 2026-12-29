using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

public sealed class Ts6ClientTests {
  [Fact]
  public async Task ReceiveLoopHandlesMultiFragmentTextBinaryBlankNonAuthInvalidJsonAndClose() {
    var fs = new FakeTs6FileSystem();
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();
    var firstSocket = new FakeTs6WebSocket();
    var secondSocket = new FakeTs6WebSocket();
    var thirdSocket = new FakeTs6WebSocket();

    // Socket 1: binary fragments, blank text, null JSON, non-auth event, invalid JSON,
    // multi-fragment auth success with empty payload (no apiKey saved), then Close with
    // State == Closed (skips CloseOutputAsync).
    firstSocket.EnqueueBinary([1, 2], endOfMessage: false);
    firstSocket.EnqueueBinary([3, 4], endOfMessage: true);
    firstSocket.EnqueueText("   ");
    firstSocket.EnqueueText("null");
    firstSocket.EnqueueText("""{"type":"talkStatusChanged"}""");
    firstSocket.EnqueueText("{not valid json");
    firstSocket.EnqueueText("""{"type":"auth",""", endOfMessage: false);
    firstSocket.EnqueueText("""
      "status":{"code":0}}
      """, endOfMessage: true);
    firstSocket.EnqueueClose(WebSocketState.Closed);

    // Socket 2: auth with nested content.apiKey, then non-Open state exit from ReceiveLoop.
    secondSocket.EnqueueText(
        """{"type":"auth","status":{"code":0},"payload":{"content":{"apiKey":"nested-k"}}}""",
        endOfMessage: true,
        nextState: WebSocketState.Aborted);

    // Socket 3: auth rejected WITHOUT cached key? No, we have nested-k now; let's test
    // rejection with null statusCode/statusMessage (missing status) and cleared cached key.
    thirdSocket.EnqueueText("""{"type":"auth"}""");

    // Socket 4: auth rejected WITHOUT cached key (now cleared) -> disconnects and backs off.
    var fourthSocket = new FakeTs6WebSocket();
    fourthSocket.EnqueueText("""{"type":"auth","status":{"code":403,"message":"denied"}}""");

    var fifthSocket = new FakeTs6WebSocket();
    var fifthConnected = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    fifthSocket.OnConnect = (_, _) => {
      fifthSocket.State = WebSocketState.Open;
      fifthConnected.TrySetResult();
      return Task.CompletedTask;
    };

    var factory = new FakeTs6WebSocketFactory(n => n switch {
      1 => firstSocket,
      2 => secondSocket,
      3 => thirdSocket,
      4 => fourthSocket,
      _ => fifthSocket,
    });

    var config = new Ts6Config {
      ReconnectInitialDelayMs = 50,
      ReconnectMaxDelayMs = 100,
    };

    await using var client = new Ts6Client(
        config,
        "/fake-state",
        logger,
        factory,
        fs,
        time,
        applyUnixFileMode: false);

    // Calling Start twice is idempotent.
    client.Start();
    client.Start();

    // After socket 1 closes -> timer 1 (50ms, reset because socket 1 authenticated).
    await time.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(50), time.RequestedDelays[0]);
    Assert.Equal(0, firstSocket.CloseOutputCount);
    Assert.True(time.FireNextPending());

    // After socket 2 exits via Aborted -> timer 2 (50ms, reset because socket 2 authenticated).
    await time.WaitForTimersAsync(2, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(50), time.RequestedDelays[1]);
    Assert.Equal("""{"apiKey":"nested-k"}""", fs.Files["/fake-state/auth.json"]);
    Assert.Empty(fs.UnixModes);
    Assert.True(time.FireNextPending());

    // Socket 3 clears stale key -> retries immediately (no timer!), then socket 4 rejects
    // without cached key -> timer 3 (50ms).
    await time.WaitForTimersAsync(3, TimeSpan.FromSeconds(5));
    Assert.False(fs.Exists("/fake-state/auth.json"));
    Assert.Equal(TimeSpan.FromMilliseconds(50), time.RequestedDelays[2]);
    Assert.True(time.FireNextPending());

    await fifthConnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await fifthSocket.WaitForSentMessageAsync(0, TimeSpan.FromSeconds(5));

    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Ignored invalid JSON", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("code=unknown", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("code=403", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunLoopHandlesConnectionErrorsExponentialBackoffAndCancellationPaths() {
    var fs = new FakeTs6FileSystem();
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    var factory = new FakeTs6WebSocketFactory(n => n switch {
      // 1: Factory itself throws (ws remains null in finally; UnexpectedClientLoopError).
      1 => throw new InvalidOperationException("factory boom"),
      // 2: WebSocketException -> delay 50 -> doubles to 100.
      2 => new FakeTs6WebSocket {
        OnConnect = (_, _) => throw new WebSocketException("ws err"),
      },
      // 3: IOException -> delay 100 -> capped at 120.
      3 => new FakeTs6WebSocket {
        OnConnect = (_, _) => throw new IOException("io err"),
      },
      // 4: HttpRequestException -> delay 120 (canceled during delay).
      4 => new FakeTs6WebSocket {
        OnConnect = (_, _) => throw new HttpRequestException("http err"),
      },
      _ => new FakeTs6WebSocket(),
    });

    var config = new Ts6Config {
      ReconnectInitialDelayMs = 50,
      ReconnectMaxDelayMs = 120,
    };

    var client = new Ts6Client(
        config,
        "/state",
        logger,
        factory,
        fs,
        time,
        applyUnixFileMode: true);

    client.Start();

    await time.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(50), time.RequestedDelays[0]);
    time.FireNextPending();

    await time.WaitForTimersAsync(2, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(100), time.RequestedDelays[1]);
    time.FireNextPending();

    await time.WaitForTimersAsync(3, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(120), time.RequestedDelays[2]);
    time.FireNextPending();

    // 4th attempt hits timer 4 (120ms); dispose cancels Task.Delay cleanly.
    await time.WaitForTimersAsync(4, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(120), time.RequestedDelays[3]);
    await client.DisposeAsync();

    // Calling Start after DisposeAsync is a no-op.
    client.Start();
    // Second DisposeAsync is a no-op.
    await client.DisposeAsync();

    Assert.Contains(
        logger.Entries,
        e => e.Level == LogLevel.Error &&
             e.Message.Contains("Unexpected error in TS6 client loop", StringComparison.Ordinal));
    Assert.Equal(
        3,
        logger.Entries.Count(
            e => e.Message.Contains("TS6 WebSocket connection error", StringComparison.Ordinal)));
  }

  [Fact]
  public async Task RunLoopHandlesConnectCancellationAndPostFinallyCancellation() {
    var fs = new FakeTs6FileSystem();
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    // Case 1: OperationCanceledException during ConnectAsync when token is NOT yet canceled
    // (hits `when (cancellationToken.IsCancellationRequested)` false -> UnexpectedClientLoopError),
    // then next connect waits for disposal cancellation (hits `when` true -> break).
    var secondConnectStarted = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var factory1 = new FakeTs6WebSocketFactory(n => n switch {
      1 => new FakeTs6WebSocket {
        OnConnect = (_, _) => throw new OperationCanceledException("spurious"),
      },
      _ => new FakeTs6WebSocket {
        OnConnect = async (_, ct) => {
          secondConnectStarted.TrySetResult();
          await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        },
      },
    });

    var client1 = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        "/state",
        logger,
        factory1,
        fs,
        time,
        applyUnixFileMode: true);
    client1.Start();

    await time.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
    time.FireNextPending();
    await secondConnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await client1.DisposeAsync();

    // Case 2: WebSocketException thrown AFTER cancellation was requested -> hits
    // `if (cancellationToken.IsCancellationRequested) break;` right after finally block.
    var connectEntered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var allowThrow = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var factory2 = new FakeTs6WebSocketFactory(_ => new FakeTs6WebSocket {
      OnConnect = async (_, _) => {
        connectEntered.TrySetResult();
        await allowThrow.Task;
        throw new WebSocketException("closed during shutdown");
      },
    });

    var client2 = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        "/state",
        logger,
        factory2,
        fs,
        time,
        applyUnixFileMode: true);
    client2.Start();

    await connectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    ValueTask disposeTask = client2.DisposeAsync();
    allowThrow.SetResult();
    await disposeTask;
  }

  [Fact]
  public async Task SendButtonPressHandlesPreChecksLockRacesCancellationErrorsAndDrain() {
    var fs = new FakeTs6FileSystem();
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    // 1. Pre-start (socket is null) and blank button return early.
    var ws = new FakeTs6WebSocket();
    var sendGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var sendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int sendCallCount = 0;

    ws.OnSend = async (buffer, _, _, ct) => {
      int call = Interlocked.Increment(ref sendCallCount);
      if (call == 1) {
        // Auth frame succeeds immediately.
        return;
      }

      if (call == 2) {
        // Hold _sendLock so queued senders can test every re-check branch and cancellation.
        sendEntered.TrySetResult();
        await sendGate.Task;
        return;
      }

      if (call == 3) {
        throw new WebSocketException("ws send err");
      }

      if (call == 4) {
        ObjectDisposedException.ThrowIf(true, "ws");
      }

      if (call == 5) {
        throw new IOException("io send err");
      }

      if (call == 6) {
        throw new InvalidOperationException("unexpected send err");
      }

      if (call == 7) {
        // Throws OperationCanceledException without either token canceled -> propagates.
        throw new OperationCanceledException("spurious send cancel");
      }

      if (call == 8) {
        // Blocks on ct until client disposal cancels _cts.
        sendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
      }
    };

    var factory = new FakeTs6WebSocketFactory(_ => ws);
    var client = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        "/state",
        logger,
        factory,
        fs,
        time,
        applyUnixFileMode: true);

    // Pre-checks: null socket, blank button.
    await client.SendButtonPressAsync("   ", true, CancellationToken.None);
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);

    // Connect, but BEFORE auth response: !_authenticated pre-check.
    client.Start();
    await WaitUntilAsync(() => sendCallCount >= 1, TimeSpan.FromSeconds(5));
    Assert.False(client.IsAuthenticated);
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);

    // Authenticate!
    ws.EnqueueText("""{"type":"auth","status":{"code":0}}""");
    await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

    // Hold _sendLock with call #2 (uses dotted button name too).
    Task holdingSend = client.SendButtonPressAsync("custom.ptt", true, CancellationToken.None);
    await sendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

    // Caller cancels while waiting for _sendLock (lockAcquired == false, propagates OCE).
    using var callerCts = new CancellationTokenSource();
    Task canceledWaiter = client.SendButtonPressAsync("ptt", true, callerCts.Token);
    await callerCts.CancelAsync();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledWaiter);

    // Release holdingSend.
    sendGate.SetResult();
    await holdingSend;

    // Calls 3, 4, 5: caught & logged (WebSocketException, ObjectDisposedException, IOException).
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);

    Assert.Equal(
        3,
        logger.Entries.Count(
            e => e.Message.Contains("Failed to send TS6 buttonPress", StringComparison.Ordinal)));

    // Call 6: unexpected exception propagates (covers `when` false branch).
    await Assert.ThrowsAsync<InvalidOperationException>(
        () => client.SendButtonPressAsync("ptt", true, CancellationToken.None));

    // Call 7: spurious OperationCanceledException propagates (covers OCE `when` false branch).
    await Assert.ThrowsAsync<OperationCanceledException>(
        () => client.SendButtonPressAsync("ptt", true, CancellationToken.None));

    // Socket not Open pre-check.
    ws.State = WebSocketState.Closed;
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);
    ws.State = WebSocketState.Open;

    // Call 8: Disposal cancels in-flight send (covers `_cts.IsCancellationRequested && !ct`
    // AND `_inFlightSends > 0` drain!).
    var inFlightGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var inFlightEntered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    ws.OnSend = async (_, _, _, ct) => {
      inFlightEntered.TrySetResult();
      try {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
      } finally {
        await inFlightGate.Task;
      }
    };

    Task drainingSend = client.SendButtonPressAsync("ptt", true, CancellationToken.None);
    await inFlightEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

    // Also test both _cts AND caller cancellation simultaneously on another queued send.
    using var bothCts = new CancellationTokenSource();
    Task bothCanceledSend = client.SendButtonPressAsync("ptt", true, bothCts.Token);

    ValueTask disposeTask = client.DisposeAsync();
    await bothCts.CancelAsync();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bothCanceledSend);

    // Release inFlightGate so _sendsDrained completes and DisposeAsync finishes.
    inFlightGate.SetResult();
    await drainingSend;
    await disposeTask;

    // Sending after disposal returns early.
    await client.SendButtonPressAsync("ptt", true, CancellationToken.None);
  }

  [Fact]
  public async Task SendButtonPressPostLockReChecksAndDisposeCloseErrorsAreHandled() {
    var fs = new FakeTs6FileSystem();
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    // Helper to test post-lock re-check branches:
    // (a) socket.State != Open after acquiring lock
    // (b) !_authenticated after acquiring lock
    // (c) socket is null after acquiring lock
    // (d) _disposed != 0 after acquiring lock
    {
      var ws = new FakeTs6WebSocket();
      var sendStarted = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseFirst = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      int calls = 0;

      ws.OnSend = async (_, _, _, _) => {
        int c = Interlocked.Increment(ref calls);
        if (c == 2) {
          sendStarted.TrySetResult();
          await releaseFirst.Task;
        }
      };

      await using var client = new Ts6Client(
          new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
          "/state",
          logger,
          new FakeTs6WebSocketFactory(_ => ws),
          fs,
          time,
          applyUnixFileMode: true);

      client.Start();
      await WaitUntilAsync(() => calls >= 1, TimeSpan.FromSeconds(5));
      ws.EnqueueText("""{"type":"auth","status":{"code":0}}""");
      await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

      // Post-lock: socket.State != Open.
      Task first = client.SendButtonPressAsync("a", true, CancellationToken.None);
      await sendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Task second = client.SendButtonPressAsync("b", true, CancellationToken.None);
      ws.State = WebSocketState.Closed;
      releaseFirst.SetResult();
      await Task.WhenAll(first, second);
      Assert.Equal(2, calls);

      // Post-lock: !_authenticated (server sends auth rejection while lock is held).
      ws.State = WebSocketState.Open;
      sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      ws.OnSend = async (_, _, _, _) => {
        sendStarted.TrySetResult();
        await releaseFirst.Task;
      };
      first = client.SendButtonPressAsync("a", true, CancellationToken.None);
      await sendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
      second = client.SendButtonPressAsync("b", true, CancellationToken.None);
      ws.EnqueueText("""{"type":"auth","status":{"code":401,"message":"revoked"}}""");
      await WaitUntilAsync(() => !client.IsAuthenticated, TimeSpan.FromSeconds(5));
      releaseFirst.SetResult();
      await Task.WhenAll(first, second);
    }

    // Post-lock: _disposed != 0 and socket == null when DisposeAsync runs while lock is held,
    // plus DisposeAsync CloseAsync throwing WebSocketException / OCE / ODE / non-Open state.
    foreach (Exception? closeException in new Exception?[] {
      new WebSocketException("close err"),
      new OperationCanceledException("close timeout"),
      new ObjectDisposedException("ws"),
      null,
    }) {
      var ws = new FakeTs6WebSocket {
        OnClose = (_, _, _) => closeException is not null
            ? throw closeException
            : Task.CompletedTask,
      };
      var authSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      int calls = 0;
      ws.OnSend = (_, _, _, _) => {
        if (Interlocked.Increment(ref calls) == 1) {
          authSent.TrySetResult();
        }
        return ValueTask.CompletedTask;
      };

      var client = new Ts6Client(
          new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
          "/state",
          logger,
          new FakeTs6WebSocketFactory(_ => ws),
          fs,
          time,
          applyUnixFileMode: true);
      client.Start();
      await authSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
      if (closeException is null) {
        // Non-Open state on Dispose skips CloseAsync.
        ws.State = WebSocketState.Aborted;
      }

      await client.DisposeAsync();
      Assert.True(ws.DisposeCount >= 1);
    }

    // SendAuthAsync canceled while waiting on _sendLock (lockAcquired == false in SendAuthAsync).
    {
      var scenarioTime = new ManualTimeProvider();
      var ws1 = new FakeTs6WebSocket();
      var sendLocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var unlockSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      int ws1Calls = 0;
      ws1.OnSend = async (_, _, _, _) => {
        if (Interlocked.Increment(ref ws1Calls) == 2) {
          sendLocked.TrySetResult();
          await unlockSend.Task;
        }
      };

      var ws2Connecting = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      var ws2 = new FakeTs6WebSocket {
        OnConnect = (_, _) => {
          ws2Connecting.TrySetResult();
          return Task.CompletedTask;
        },
      };
      ws2.State = WebSocketState.Open;

      var ws3Connecting = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      var ws3 = new FakeTs6WebSocket {
        OnConnect = (_, _) => {
          ws3Connecting.TrySetResult();
          return Task.CompletedTask;
        },
      };
      ws3.State = WebSocketState.Open;

      var client = new Ts6Client(
          new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
          "/state",
          logger,
          new FakeTs6WebSocketFactory(n => n switch {
            1 => ws1,
            2 => ws2,
            _ => ws3,
          }),
          fs,
          scenarioTime,
          applyUnixFileMode: true);
      client.Start();
      await WaitUntilAsync(() => ws1Calls >= 1, TimeSpan.FromSeconds(5));
      ws1.EnqueueText("""{"type":"auth","status":{"code":0}}""");
      await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

      // Hold _sendLock on ws1, then drop ws1 so RunLoop nulls _socket while ws1 waits for
      // reconnect timer -> queued send deterministically sees socket == null after lock!
      Task holdLock = client.SendButtonPressAsync("hold", true, CancellationToken.None);
      await sendLocked.Task.WaitAsync(TimeSpan.FromSeconds(5));

      Task postNullSocketSend = client.SendButtonPressAsync(
          "after-drop",
          true,
          CancellationToken.None);

      ws1.EnqueueClose(WebSocketState.CloseReceived);
      await scenarioTime.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
      unlockSend.SetResult();
      await Task.WhenAll(holdLock, postNullSocketSend);

      // Reconnect ws2, hold _sendLock, then drop ws2 so RunLoop reconnects with ws3 and blocks
      // inside SendAuthAsync waiting on _sendLock; DisposeAsync cancels SendAuthAsync
      // (lockAcquired == false).
      var ws2SendGate = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      var ws2SendEntered = new TaskCompletionSource(
          TaskCreationOptions.RunContinuationsAsynchronously);
      int ws2Calls = 0;
      ws2.OnSend = async (_, _, _, _) => {
        if (Interlocked.Increment(ref ws2Calls) == 2) {
          ws2SendEntered.TrySetResult();
          await ws2SendGate.Task;
        }
      };

      scenarioTime.FireNextPending();
      await ws2Connecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
      await WaitUntilAsync(() => ws2Calls >= 1, TimeSpan.FromSeconds(5));
      ws2.EnqueueText("""{"type":"auth","status":{"code":0}}""");
      await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

      Task holdOnWs2 = client.SendButtonPressAsync("hold2", true, CancellationToken.None);
      await ws2SendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

      ws2.EnqueueClose(WebSocketState.CloseReceived);
      await scenarioTime.WaitForTimersAsync(2, TimeSpan.FromSeconds(5));
      scenarioTime.FireNextPending();
      await ws3Connecting.Task.WaitAsync(TimeSpan.FromSeconds(5));

      // Dispose cancels SendAuthAsync while it is waiting for _sendLock (lockAcquired == false).
      ValueTask disposeTask = client.DisposeAsync();
      ws2SendGate.SetResult();
      await holdOnWs2;
      await disposeTask;
    }

    // ReceiveLoopAsync exits cleanly via !cancellationToken.IsCancellationRequested when
    // disposal cancels _cts right before ReceiveAsync returns a non-auth text frame.
    {
      var ws = new FakeTs6WebSocket();
      Ts6Client? loopClient = null;
      Task? pendingDispose = null;
      int recvStep = 0;
      ws.OnReceive = (buffer, ct) => {
        int step = Interlocked.Increment(ref recvStep);
        string msg;
        if (step == 1) {
          msg = """{"type":"auth","status":{"code":0}}""";
        } else {
          // Synchronously initiate DisposeAsync (canceling _cts) before returning a frame so
          // the next iteration of ReceiveLoopAsync's while condition deterministically sees
          // cancellationToken.IsCancellationRequested == true.
          pendingDispose = loopClient!.DisposeAsync().AsTask();
          msg = """{"type":"noop"}""";
        }

        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(msg);
        Array.Copy(bytes, 0, buffer.Array!, buffer.Offset, bytes.Length);
        return Task.FromResult(
            new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true));
      };

      loopClient = new Ts6Client(
          new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
          "/state",
          logger,
          new FakeTs6WebSocketFactory(_ => ws),
          fs,
          time,
          applyUnixFileMode: true);
      loopClient.Start();

      await WaitUntilAsync(() => pendingDispose is not null, TimeSpan.FromSeconds(5));
      await pendingDispose!;
    }

    // DisposeAsync before Start (_loopTask is null, socket is null).
    var idleClient = new Ts6Client(
        new Ts6Config(),
        "/state",
        logger,
        new FakeTs6WebSocketFactory(_ => new FakeTs6WebSocket()),
        fs,
        time,
        applyUnixFileMode: true);
    await idleClient.DisposeAsync();
  }

  [Fact]
  public async Task AuthFileLoadSaveAndDeleteCoverAllBranchesAndErrorPaths() {
    var logger = new CapturingLogger();
    var time = new ManualTimeProvider();
    var factory = new FakeTs6WebSocketFactory(_ => new FakeTs6WebSocket());

    // 1. LoadApiKey: missing, valid, blank, null JSON, JsonException, IOException,
    //    UnauthorizedAccessException, and unexpected exception.
    var fs = new FakeTs6FileSystem();
    await using var client = new Ts6Client(
        new Ts6Config(),
        "/state",
        logger,
        factory,
        fs,
        time,
        applyUnixFileMode: true);

    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.Files["/state/auth.json"] = """{"apiKey":"abc"}""";
    Assert.Equal("abc", client.LoadApiKey());

    fs.Files["/state/auth.json"] = """{"apiKey":"   "}""";
    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.Files["/state/auth.json"] = "null";
    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.Files["/state/auth.json"] = "{broken";
    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.OnReadAllText = _ => throw new IOException("read io");
    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.OnReadAllText = _ => throw new UnauthorizedAccessException("read perm");
    Assert.Equal(string.Empty, client.LoadApiKey());

    fs.OnReadAllText = _ => throw new InvalidOperationException("read unexpected");
    Assert.Throws<InvalidOperationException>(() => client.LoadApiKey());
    fs.OnReadAllText = null;

    // 2. SaveApiKey: with unix mode, without dir (empty stateDirectory), IOException,
    //    UnauthorizedAccessException, unexpected exception.
    client.SaveApiKey("saved-key");
    Assert.Equal("""{"apiKey":"saved-key"}""", fs.Files["/state/auth.json"]);
    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, fs.UnixModes["/state/auth.json"]);

    await using var noDirClient = new Ts6Client(
        new Ts6Config(),
        string.Empty,
        logger,
        factory,
        fs,
        time,
        applyUnixFileMode: false);
    noDirClient.SaveApiKey("no-dir-key");
    Assert.Equal("""{"apiKey":"no-dir-key"}""", fs.Files["auth.json"]);

    fs.OnOpenWrite = (_, _) => throw new IOException("write io");
    client.SaveApiKey("x");

    fs.OnOpenWrite = (_, _) => throw new UnauthorizedAccessException("write perm");
    client.SaveApiKey("x");

    fs.OnOpenWrite = (_, _) => throw new InvalidOperationException("write unexpected");
    Assert.Throws<InvalidOperationException>(() => client.SaveApiKey("x"));
    fs.OnOpenWrite = null;

    // 3. DeleteApiKeyFile: missing, existing, IOException, UnauthorizedAccessException,
    //    unexpected exception.
    client.DeleteApiKeyFile();
    Assert.False(fs.Exists("/state/auth.json"));
    // Calling again when file does not exist is a no-op.
    client.DeleteApiKeyFile();

    fs.Files["/state/auth.json"] = """{"apiKey":"stale"}""";
    fs.OnDelete = _ => throw new IOException("del io");
    client.DeleteApiKeyFile();

    fs.OnDelete = _ => throw new UnauthorizedAccessException("del perm");
    client.DeleteApiKeyFile();

    fs.OnDelete = _ => throw new InvalidOperationException("del unexpected");
    Assert.Throws<InvalidOperationException>(() => client.DeleteApiKeyFile());
    fs.OnDelete = null;

    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Failed to read TS6 auth file", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Failed to persist TS6 API key", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Failed to remove stale TS6 auth file", StringComparison.Ordinal));
  }

  [Fact]
  public async Task ClientWebSocketAdapterClosesCleanlyOverLoopback() {
    await using var server = new LoopbackWebSocketServer(
        (_, _) => """{"type":"auth","status":{"code":0}}""");
    server.Start();

    using ITs6WebSocket ws = ClientWebSocketFactory.Instance.Create();
    await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/"), CancellationToken.None);
    Assert.Equal(WebSocketState.Open, ws.State);

    await ws.CloseAsync(
        WebSocketCloseStatus.NormalClosure,
        "clean close",
        CancellationToken.None);
    Assert.Equal(WebSocketState.Closed, ws.State);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline) {
      if (condition()) {
        return;
      }

      await Task.Delay(10);
    }

    Assert.True(condition(), $"Condition was not met within {timeout.TotalMilliseconds} ms.");
  }
}
