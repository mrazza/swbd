using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

public sealed class Ts6ClientTests {
  private const UnixFileMode _ownerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
  private const UnixFileMode _readOnlyDirMode =
      UnixFileMode.UserRead | UnixFileMode.UserExecute |
      UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
      UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
  private const UnixFileMode _writableDirMode = _readOnlyDirMode | UnixFileMode.UserWrite;

  [Fact]
  public async Task ReceiveLoopHandlesMultiFragmentTextBinaryBlankNonAuthInvalidJsonAndClose() {
    using var temp = new TempDirectoryScope("ts6-recv");
    string authFile = temp.Combine("auth.json");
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

    // Socket 3: rejection with missing status fields clears the cached key and retries immediately.
    thirdSocket.EnqueueText("""{"type":"auth"}""");

    // Socket 4: auth rejected without cached key disconnects and backs off.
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

    await using var client = new Ts6Client(config, temp.Path, logger, factory, time);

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
    Assert.Equal("""{"apiKey":"nested-k"}""", File.ReadAllText(authFile));
    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
      Assert.Equal(_ownerReadWrite, File.GetUnixFileMode(authFile));
    }

    Assert.True(time.FireNextPending());

    // Socket 3 clears stale key -> retries immediately (no timer!), then socket 4 rejects
    // without cached key -> timer 3 (50ms).
    await time.WaitForTimersAsync(3, TimeSpan.FromSeconds(5));
    Assert.False(File.Exists(authFile));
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
    using var temp = new TempDirectoryScope("ts6-backoff");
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

    var client = new Ts6Client(config, temp.Path, logger, factory, time);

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
    using var temp = new TempDirectoryScope("ts6-cancel");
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
        temp.Path,
        logger,
        factory1,
        time);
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
        temp.Path,
        logger,
        factory2,
        time);
    client2.Start();

    await connectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    ValueTask disposeTask = client2.DisposeAsync();
    allowThrow.SetResult();
    await disposeTask;
  }

  [Fact]
  public async Task SendButtonPressHandlesPreChecksLockRacesCancellationErrorsAndDrain() {
    using var temp = new TempDirectoryScope("ts6-send");
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    // 1. Pre-start (socket is null) and blank button return early.
    var ws = new FakeTs6WebSocket();
    var sendGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var sendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int sendCallCount = 0;

    ws.OnSend = (_, _, _, ct) => HandleScriptedSendAsync(
        Interlocked.Increment(ref sendCallCount),
        sendEntered,
        sendGate,
        ct);

    var factory = new FakeTs6WebSocketFactory(_ => ws);
    var client = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        temp.Path,
        logger,
        factory,
        time);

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

    // Disposal cancels in-flight send (covers `_cts.IsCancellationRequested && !ct`
    // AND `_inFlightSends > 0` drain).
    var inFlightGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var inFlightEntered = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    ws.OnSend = (_, _, _, ct) => HandleDrainingSendAsync(inFlightEntered, inFlightGate, ct);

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
  public async Task SendButtonPressPostLockReChecksHandleStateAndAuthChanges() {
    using var temp = new TempDirectoryScope("ts6-postlock");
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();
    var ws = new FakeTs6WebSocket();
    var sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
        temp.Path,
        logger,
        new FakeTs6WebSocketFactory(_ => ws),
        time);

    client.Start();
    await WaitUntilAsync(() => calls >= 1, TimeSpan.FromSeconds(5));
    ws.EnqueueText("""{"type":"auth","status":{"code":0}}""");
    await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

    // Post-lock re-check when socket.State changes away from Open.
    Task first = client.SendButtonPressAsync("a", true, CancellationToken.None);
    await sendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Task second = client.SendButtonPressAsync("b", true, CancellationToken.None);
    ws.State = WebSocketState.Closed;
    releaseFirst.SetResult();
    await Task.WhenAll(first, second);
    Assert.Equal(2, calls);

    // Post-lock re-check when authentication is revoked while lock is held.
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

  [Fact]
  public async Task DisposeAsyncHandlesCloseErrorsNonOpenSocketAndIdleClient() {
    using var temp = new TempDirectoryScope("ts6-dispose");
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();

    // DisposeAsync tolerates CloseAsync throwing WebSocketException / OCE / ODE and non-Open state.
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
          temp.Path,
          logger,
          new FakeTs6WebSocketFactory(_ => ws),
          time);
      client.Start();
      await authSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
      if (closeException is null) {
        // Non-Open state on Dispose skips CloseAsync.
        ws.State = WebSocketState.Aborted;
      }

      await client.DisposeAsync();
      Assert.True(ws.DisposeCount >= 1);
    }

    // DisposeAsync before Start (_loopTask is null, socket is null).
    var idleClient = new Ts6Client(
        new Ts6Config(),
        temp.Path,
        logger,
        new FakeTs6WebSocketFactory(_ => new FakeTs6WebSocket()),
        time);
    await idleClient.DisposeAsync();
  }

  [Fact]
  public async Task SendButtonPressAndSendAuthHandleSocketDropAndLockCancellation() {
    using var temp = new TempDirectoryScope("ts6-lock-cancel");
    var logger = new CapturingLogger();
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
      State = WebSocketState.Open,
    };

    var ws3Connecting = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var ws3 = new FakeTs6WebSocket {
      OnConnect = (_, _) => {
        ws3Connecting.TrySetResult();
        return Task.CompletedTask;
      },
      State = WebSocketState.Open,
    };

    var client = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        temp.Path,
        logger,
        new FakeTs6WebSocketFactory(n => n switch {
          1 => ws1,
          2 => ws2,
          _ => ws3,
        }),
        scenarioTime);
    client.Start();
    await WaitUntilAsync(() => ws1Calls >= 1, TimeSpan.FromSeconds(5));
    ws1.EnqueueText("""{"type":"auth","status":{"code":0}}""");
    await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

    // Hold _sendLock on ws1, then drop ws1 so RunLoop nulls _socket while waiting for the
    // reconnect timer; the queued send deterministically sees socket == null after locking.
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

  [Fact]
  public async Task ReceiveLoopExitsCleanlyWhenCanceledBeforeFrameReturn() {
    using var temp = new TempDirectoryScope("ts6-recv-cancel");
    var time = new ManualTimeProvider();
    var logger = new CapturingLogger();
    var ws = new FakeTs6WebSocket();
    Ts6Client? loopClient = null;
    Task? pendingDispose = null;
    int recvStep = 0;

    ws.OnReceive = (buffer, _) => HandleDisposeBeforeFrameReturnAsync(
        Interlocked.Increment(ref recvStep),
        buffer,
        () => pendingDispose = loopClient!.DisposeAsync().AsTask());

    loopClient = new Ts6Client(
        new Ts6Config { ReconnectInitialDelayMs = 10, ReconnectMaxDelayMs = 20 },
        temp.Path,
        logger,
        new FakeTs6WebSocketFactory(_ => ws),
        time);
    loopClient.Start();

    await WaitUntilAsync(() => pendingDispose is not null, TimeSpan.FromSeconds(5));
    await pendingDispose!;
  }

  [Fact]
  public async Task AuthFileLoadSaveAndDeleteCoverAllBranchesAndErrorPaths() {
    using var temp = new TempDirectoryScope("ts6-authfile");
    string stateDir = temp.Combine("state");
    string authFile = Path.Combine(stateDir, "auth.json");
    var logger = new CapturingLogger();
    var time = new ManualTimeProvider();
    var factory = new FakeTs6WebSocketFactory(_ => new FakeTs6WebSocket());

    // 1. LoadApiKey: missing, valid, blank, null JSON, JsonException, IOException,
    //    and UnauthorizedAccessException.
    await using var client = new Ts6Client(new Ts6Config(), stateDir, logger, factory, time);

    Assert.Equal(string.Empty, client.LoadApiKey());

    Directory.CreateDirectory(stateDir);
    File.WriteAllText(authFile, """{"apiKey":"abc"}""");
    Assert.Equal("abc", client.LoadApiKey());

    File.WriteAllText(authFile, """{"apiKey":"   "}""");
    Assert.Equal(string.Empty, client.LoadApiKey());

    File.WriteAllText(authFile, "null");
    Assert.Equal(string.Empty, client.LoadApiKey());

    File.WriteAllText(authFile, "{broken");
    Assert.Equal(string.Empty, client.LoadApiKey());

    using (var locked = new FileStream(
        authFile,
        FileMode.Open,
        FileAccess.ReadWrite,
        FileShare.None)) {
      Assert.Equal(string.Empty, client.LoadApiKey());
    }

    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
      File.SetUnixFileMode(authFile, UnixFileMode.None);
      try {
        Assert.Equal(string.Empty, client.LoadApiKey());
      } finally {
        File.SetUnixFileMode(authFile, _ownerReadWrite);
      }
    }

    // 2. SaveApiKey: creates directory, writes JSON, sets 0600 mode, and handles IOException
    //    (file-as-stateDirectory) and UnauthorizedAccessException (0555 directory).
    string nestedStateDir = temp.Combine("nested-state");
    string nestedAuthFile = Path.Combine(nestedStateDir, "auth.json");
    await using var nestedClient = new Ts6Client(
        new Ts6Config(),
        nestedStateDir,
        logger,
        factory,
        time);
    nestedClient.SaveApiKey("saved-key");
    Assert.Equal("""{"apiKey":"saved-key"}""", File.ReadAllText(nestedAuthFile));
    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
      Assert.Equal(_ownerReadWrite, File.GetUnixFileMode(nestedAuthFile));
    }

    string fileAsDir = temp.Combine("not-a-directory");
    File.WriteAllText(fileAsDir, "blocker");
    await using var ioErrorClient = new Ts6Client(
        new Ts6Config(),
        fileAsDir,
        logger,
        factory,
        time);
    ioErrorClient.SaveApiKey("x");

    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
      string readOnlyDir = temp.Combine("ro-save");
      Directory.CreateDirectory(readOnlyDir);
      File.SetUnixFileMode(readOnlyDir, _readOnlyDirMode);
      try {
        await using var unauthSaveClient = new Ts6Client(
            new Ts6Config(),
            readOnlyDir,
            logger,
            factory,
            time);
        unauthSaveClient.SaveApiKey("x");
      } finally {
        File.SetUnixFileMode(readOnlyDir, _writableDirMode);
      }
    }

    // 3. DeleteApiKeyFile: existing, missing (no-op), and UnauthorizedAccessException (0555 dir).
    nestedClient.DeleteApiKeyFile();
    Assert.False(File.Exists(nestedAuthFile));
    nestedClient.DeleteApiKeyFile();

    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()) {
      string lockedDeleteDir = temp.Combine("ro-delete");
      Directory.CreateDirectory(lockedDeleteDir);
      string lockedAuthFile = Path.Combine(lockedDeleteDir, "auth.json");
      File.WriteAllText(lockedAuthFile, """{"apiKey":"stale"}""");
      File.SetUnixFileMode(lockedDeleteDir, _readOnlyDirMode);
      try {
        await using var unauthDeleteClient = new Ts6Client(
            new Ts6Config(),
            lockedDeleteDir,
            logger,
            factory,
            time);
        unauthDeleteClient.DeleteApiKeyFile();
      } finally {
        File.SetUnixFileMode(lockedDeleteDir, _writableDirMode);
      }

      Assert.True(File.Exists(lockedAuthFile));
    }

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

  private static async ValueTask HandleScriptedSendAsync(
      int call,
      TaskCompletionSource sendEntered,
      TaskCompletionSource sendGate,
      CancellationToken cancellationToken) {
    switch (call) {
      case 1:
        // Auth frame succeeds immediately.
        return;
      case 2:
        // Hold _sendLock so queued senders can test lock contention and cancellation.
        sendEntered.TrySetResult();
        await sendGate.Task;
        return;
      case 3:
        throw new WebSocketException("ws send err");
      case 4:
        ObjectDisposedException.ThrowIf(true, "ws");
        return;
      case 5:
        throw new IOException("io send err");
      case 6:
        throw new InvalidOperationException("unexpected send err");
      case 7:
        // Throws OperationCanceledException without either token canceled -> propagates.
        throw new OperationCanceledException("spurious send cancel");
      default:
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return;
    }
  }

  private static async ValueTask HandleDrainingSendAsync(
      TaskCompletionSource inFlightEntered,
      TaskCompletionSource inFlightGate,
      CancellationToken cancellationToken) {
    inFlightEntered.TrySetResult();
    try {
      await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    } finally {
      await inFlightGate.Task;
    }
  }

  private static Task<WebSocketReceiveResult> HandleDisposeBeforeFrameReturnAsync(
      int step,
      ArraySegment<byte> buffer,
      Action startDispose) {
    string msg;
    if (step == 1) {
      msg = """{"type":"auth","status":{"code":0}}""";
    } else {
      // Synchronously initiate DisposeAsync (canceling _cts) before returning a frame so
      // the next iteration of ReceiveLoopAsync's while condition deterministically sees
      // cancellationToken.IsCancellationRequested == true.
      startDispose();
      msg = """{"type":"noop"}""";
    }

    byte[] bytes = Encoding.UTF8.GetBytes(msg);
    Array.Copy(bytes, 0, buffer.Array!, buffer.Offset, bytes.Length);
    return Task.FromResult(
        new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true));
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
