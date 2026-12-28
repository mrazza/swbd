using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Switchboard.Abstractions;
using Switchboard.Plugins.Ts6;

namespace Switchboard.Tests;

public sealed class Ts6PluginTests {
  private sealed class MockTs6Server : IAsyncDisposable {
    private readonly Func<JsonElement, int, string> _authResponder;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _messages = new();
    private readonly SemaphoreSlim _messageSignal = new(0);
    private readonly Lock _socketLock = new();

    public int Port { get; }

    private Task? _acceptTask;
    private WebSocket? _currentSocket;
    private int _connectionCount;

    public MockTs6Server(Func<JsonElement, int, string> authResponder) {
      _authResponder = authResponder;
      Port = GetFreeTcpPort();
      _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start() {
      _listener.Start();
      _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public async Task CloseCurrentClientAsync() {
      WebSocket? ws;
      lock (_socketLock) {
        ws = _currentSocket;
      }

      if (ws is not null && ws.State == WebSocketState.Open) {
        try {
          await ws.CloseAsync(
              WebSocketCloseStatus.NormalClosure,
              "Server dropped connection",
              CancellationToken.None);
        } catch (WebSocketException) {
          // Ignore close races.
        }
      }
    }

    public async Task<JsonDocument> WaitForMessageAsync(
        Func<JsonDocument, bool> predicate,
        TimeSpan timeout) {
      DateTime deadline = DateTime.UtcNow + timeout;
      List<string> deferred = [];

      try {
        while (DateTime.UtcNow < deadline) {
          while (_messages.TryDequeue(out string? raw)) {
            var doc = JsonDocument.Parse(raw);
            if (predicate(doc)) {
              return doc;
            }

            doc.Dispose();
            deferred.Add(raw);
          }

          TimeSpan remaining = deadline - DateTime.UtcNow;
          if (remaining <= TimeSpan.Zero) {
            break;
          }

          await _messageSignal.WaitAsync(remaining);
        }
      } finally {
        foreach (string msg in deferred) {
          _messages.Enqueue(msg);
        }
      }

      throw new TimeoutException("Expected WebSocket message was not received in time.");
    }

    public async ValueTask DisposeAsync() {
      await _cts.CancelAsync();
      _listener.Stop();

      if (_acceptTask is not null) {
        try {
          await _acceptTask;
        } catch (OperationCanceledException) {
          // Expected on shutdown.
        }
      }

      _listener.Close();
      _cts.Dispose();
      _messageSignal.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct) {
      while (!ct.IsCancellationRequested) {
        HttpListenerContext ctx;
        try {
          ctx = await _listener.GetContextAsync().WaitAsync(ct);
        } catch (OperationCanceledException) {
          break;
        } catch (HttpListenerException) {
          break;
        } catch (ObjectDisposedException) {
          break;
        }

        if (!ctx.Request.IsWebSocketRequest) {
          ctx.Response.StatusCode = 400;
          ctx.Response.Close();
          continue;
        }

        int connIndex = Interlocked.Increment(ref _connectionCount);
        HttpListenerWebSocketContext wsCtx = await ctx.AcceptWebSocketAsync(subProtocol: null);
        _ = HandleClientAsync(wsCtx.WebSocket, connIndex, ct);
      }
    }

    private async Task HandleClientAsync(WebSocket ws, int connIndex, CancellationToken ct) {
      lock (_socketLock) {
        _currentSocket = ws;
      }

      byte[] buffer = new byte[4096];
      using var ms = new MemoryStream();

      try {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open) {
          WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, ct);
          if (result.MessageType == WebSocketMessageType.Close) {
            if (ws.State == WebSocketState.CloseReceived) {
              await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, ct);
            }
            break;
          }

          ms.Write(buffer, 0, result.Count);
          if (!result.EndOfMessage) {
            continue;
          }

          string json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
          ms.SetLength(0);

          _messages.Enqueue(json);
          _messageSignal.Release();

          using var doc = JsonDocument.Parse(json);
          if (doc.RootElement.TryGetProperty("type", out JsonElement typeProp) &&
              string.Equals(typeProp.GetString(), "auth", StringComparison.OrdinalIgnoreCase)) {
            string reply = _authResponder(doc.RootElement, connIndex);
            byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
            await ws.SendAsync(replyBytes, WebSocketMessageType.Text, endOfMessage: true, ct);
          }
        }
      } catch (OperationCanceledException) {
        // Expected on shutdown.
      } catch (WebSocketException) {
        // Client closed connection.
      } finally {
        lock (_socketLock) {
          if (ReferenceEquals(_currentSocket, ws)) {
            _currentSocket = null;
          }
        }

        ws.Dispose();
      }
    }

    private static int GetFreeTcpPort() {
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
  }

  [Fact]
  public async Task AuthHandshakeAndZeroSixHundredPersistenceWorkEndToEnd() {
    using var temp = new TempDirectoryScope("ts6-auth");
    await using var server = new MockTs6Server((authMsg, _) => {
      return """
        {
          "type": "auth",
          "status": { "code": 0 },
          "payload": { "apiKey": "secret-api-key-123" }
        }
        """;
    });
    server.Start();

    var logger = new CapturingLogger();
    await using var plugin = new Ts6Plugin();
    JsonElement cfg = JsonSerializer.SerializeToElement(new {
      host = "127.0.0.1",
      port = server.Port,
      appIdentifier = "dev.switchboard.test",
      appName = "Switchboard Test",
      appVersion = "1.2.3",
      appDescription = "Test client",
      reconnectInitialDelayMs = 50,
      reconnectMaxDelayMs = 200,
    });

    await plugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, logger),
        cfg,
        CancellationToken.None);

    JsonDocument authDoc = await server.WaitForMessageAsync(
        doc => doc.RootElement.TryGetProperty("type", out JsonElement t) &&
               t.GetString() == "auth",
        TimeSpan.FromSeconds(5));

    using (authDoc) {
      JsonElement payload = authDoc.RootElement.GetProperty("payload");
      Assert.Equal("dev.switchboard.test", payload.GetProperty("identifier").GetString());
      Assert.Equal("1.2.3", payload.GetProperty("version").GetString());
      Assert.Equal("Switchboard Test", payload.GetProperty("name").GetString());
      Assert.Equal("Test client", payload.GetProperty("description").GetString());
      Assert.Equal(string.Empty, payload.GetProperty("content").GetProperty("apiKey").GetString());
    }

    string authFile = temp.Combine("auth.json");
    await WaitUntilAsync(() => File.Exists(authFile), TimeSpan.FromSeconds(5));

    string savedJson = await File.ReadAllTextAsync(authFile);
    using (var savedDoc = JsonDocument.Parse(savedJson)) {
      Assert.Equal("secret-api-key-123", savedDoc.RootElement.GetProperty("apiKey").GetString());
    }

    if (OperatingSystem.IsLinux()) {
      UnixFileMode mode = File.GetUnixFileMode(authFile);
      Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }
  }

  [Fact]
  public async Task ReconnectUsesCachedApiKeyAndRecoversFromStaleKeyRejection() {
    using var temp = new TempDirectoryScope("ts6-reconnect");
    string authFile = temp.Combine("auth.json");
    await File.WriteAllTextAsync(authFile, """{"apiKey":"cached-stale-key"}""");

    int authAttempt = 0;
    await using var server = new MockTs6Server((authMsg, _) => {
      int attempt = Interlocked.Increment(ref authAttempt);
      string key = authMsg.GetProperty("payload")
          .GetProperty("content")
          .GetProperty("apiKey")
          .GetString() ?? string.Empty;

      if (attempt == 1 && key == "cached-stale-key") {
        return """
          {
            "type": "auth",
            "status": { "code": 401, "message": "Invalid apiKey" }
          }
          """;
      }

      return """
        {
          "type": "auth",
          "status": { "code": 0 },
          "payload": { "apiKey": "fresh-key-456" }
        }
        """;
    });
    server.Start();

    await using var plugin = new Ts6Plugin();
    JsonElement cfg = JsonSerializer.SerializeToElement(new {
      port = server.Port,
      reconnectInitialDelayMs = 50,
      reconnectMaxDelayMs = 200,
    });

    await plugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, new CapturingLogger()),
        cfg,
        CancellationToken.None);

    // First auth uses cached key, gets rejected.
    JsonDocument firstAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == "cached-stale-key",
        TimeSpan.FromSeconds(5));
    firstAuth.Dispose();

    // Second auth immediately retries with empty apiKey.
    JsonDocument secondAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == string.Empty,
        TimeSpan.FromSeconds(5));
    secondAuth.Dispose();

    await WaitUntilAsync(
        () => File.Exists(authFile) &&
              File.ReadAllText(authFile).Contains("fresh-key-456", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    // Drop the active socket and verify automatic reconnect sends the newly cached key.
    await server.CloseCurrentClientAsync();

    JsonDocument thirdAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == "fresh-key-456",
        TimeSpan.FromSeconds(5));
    thirdAuth.Dispose();
  }

  [Fact]
  public async Task ButtonPressNonBlockingTapAndDisposeReleaseWork() {
    using var temp = new TempDirectoryScope("ts6-actions");
    var clientAuthenticated = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);

    await using var server = new MockTs6Server((_, _) => {
      return """
        {
          "type": "auth",
          "status": { "code": 0 },
          "payload": { "apiKey": "ok" }
        }
        """;
    });
    server.Start();

    var logger = new CapturingLogger();
    var plugin = new Ts6Plugin();
    try {
      JsonElement cfg = JsonSerializer.SerializeToElement(new {
        port = server.Port,
        appIdentifier = "dev.switchboard.ts6",
        reconnectInitialDelayMs = 40,
        reconnectMaxDelayMs = 100,
      });

      await plugin.InitializeAsync(
          new PluginContext("ts6", temp.Path, temp.Path, logger),
          cfg,
          CancellationToken.None);

      // Wait for auth to complete on both sides.
      using JsonDocument authDoc = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "auth",
          TimeSpan.FromSeconds(5));
      await WaitUntilAsync(
          () => logger.Entries.Any(
              e => e.Message.Contains("Authenticated", StringComparison.Ordinal)),
          TimeSpan.FromSeconds(5));
      clientAuthenticated.TrySetResult();

      // 1. Hold button press & release.
      await plugin.ExecuteAsync(
          ButtonInvocation("ptt", "button", TriggerPhase.Pressed, new { button = "ptt" }),
          CancellationToken.None);
      await plugin.ExecuteAsync(
          ButtonInvocation("ptt", "button", TriggerPhase.Released, new { button = "ptt" }),
          CancellationToken.None);

      using JsonDocument pttDown = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "dev.switchboard.ts6.ptt" &&
                 doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));

      using JsonDocument pttUp = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "dev.switchboard.ts6.ptt" &&
                 !doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));

      // 2. Non-blocking tap with already-dotted button name.
      var sw = Stopwatch.StartNew();
      await plugin.ExecuteAsync(
          ButtonInvocation(
              "mute",
              "tap",
              TriggerPhase.Pressed,
              new { button = "custom.mute", durationMs = 150 }),
          CancellationToken.None);
      sw.Stop();
      Assert.True(
          sw.ElapsedMilliseconds < 100,
          $"tap blocked caller for {sw.ElapsedMilliseconds} ms");

      using JsonDocument tapDown = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "custom.mute" &&
                 doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));

      using JsonDocument tapUp = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "custom.mute" &&
                 !doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));

      // 3. Press without release, then DisposeAsync must release button before closing.
      await plugin.ExecuteAsync(
          ButtonInvocation("stuck", "button", TriggerPhase.Pressed, new { button = "stuck" }),
          CancellationToken.None);

      using JsonDocument stuckDown = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "dev.switchboard.ts6.stuck" &&
                 doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));

      await plugin.DisposeAsync();

      using JsonDocument stuckUp = await server.WaitForMessageAsync(
          doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
                 doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
                 "dev.switchboard.ts6.stuck" &&
                 !doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
          TimeSpan.FromSeconds(5));
    } finally {
      await plugin.DisposeAsync();
    }
  }

  [Fact]
  public async Task ConcurrentSendButtonPressRacingDisposeCompletesWithoutThrowingOrHanging() {
    using var temp = new TempDirectoryScope("ts6-dispose-race");
    await using var server = new MockTs6Server((_, _) => {
      return """
        {
          "type": "auth",
          "status": { "code": 0 },
          "payload": { "apiKey": "race-key" }
        }
        """;
    });
    server.Start();

    var logger = new CapturingLogger();
    var config = new Ts6Config {
      Host = "127.0.0.1",
      Port = server.Port,
      ReconnectInitialDelayMs = 20,
      ReconnectMaxDelayMs = 50,
    };

    for (int round = 0; round < 12; round++) {
      var client = new Ts6Client(config, temp.Path, logger);
      try {
        client.Start();
        await WaitUntilAsync(() => client.IsAuthenticated, TimeSpan.FromSeconds(5));

        int stopSending = 0;
        var startGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var senders = new Task[16];
        for (int i = 0; i < senders.Length; i++) {
          int callerIndex = i;
          senders[i] = Task.Run(async () => {
            await startGate.Task;
            int step = 0;
            while (Volatile.Read(ref stopSending) == 0 && step < 200) {
              await client.SendButtonPressAsync(
                  "ptt",
                  (callerIndex + step) % 2 == 0,
                  CancellationToken.None);
              step++;
            }
          });
        }

        startGate.SetResult();
        await Task.Delay(2);

        ValueTask disposeTask = client.DisposeAsync();
        await disposeTask.AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        Volatile.Write(ref stopSending, 1);
        await Task.WhenAll(senders).WaitAsync(TimeSpan.FromSeconds(5));
      } finally {
        await client.DisposeAsync();
      }
    }
  }

  [Fact]
  public void Ts6ConfigDefaultsComeFromPluginAssemblyAndAllowOverrides() {
    var defaults = Ts6Config.Parse(null);

    Assert.Equal("Switchboard TS6 Plugin", defaults.AppName);
    Assert.Equal("1.0.0", defaults.AppVersion);
    Assert.Equal("TeamSpeak 6 Remote Apps plugin for Switchboard", defaults.AppDescription);

    using var doc = JsonDocument.Parse("""
      {
        "appName": "Custom Name",
        "appVersion": "2.3.4",
        "appDescription": "Custom Description"
      }
      """);
    var overridden = Ts6Config.Parse(doc.RootElement);

    Assert.Equal("Custom Name", overridden.AppName);
    Assert.Equal("2.3.4", overridden.AppVersion);
    Assert.Equal("Custom Description", overridden.AppDescription);
  }

  private static ActionInvocation ButtonInvocation(
      string bindingId,
      string action,
      TriggerPhase phase,
      object parameters) {
    JsonElement elem = JsonSerializer.SerializeToElement(parameters);
    return new ActionInvocation(
        bindingId,
        action,
        phase,
        elem,
        KeyCode.MouseSide,
        ModifierMask.None);
  }

  private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline) {
      if (condition()) {
        return;
      }

      await Task.Delay(15);
    }

    Assert.True(condition(), $"Condition was not met within {timeout.TotalMilliseconds} ms.");
  }
}
