using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;
using Switchboard.Plugins.Ts6;
using Switchboard.Plugins.Ts6.Protocol;

namespace Switchboard.Tests;

public sealed class Ts6PluginTests {
  [Fact]
  public void PluginMetadataVersionFallbackAndProtocolModelsWork() {
    var plugin = new Ts6Plugin();
    Assert.Equal("ts6", plugin.Id);
    Assert.Equal("TeamSpeak 6 Remote Apps", plugin.Name);
    Assert.NotNull(plugin.Version);
    Assert.Equal(new Version(0, 1, 0), Ts6Plugin.ResolveVersion(null));
    Assert.Equal(new Version(3, 4, 5), Ts6Plugin.ResolveVersion(new Version(3, 4, 5)));

    var authResponse = new AuthResponse {
      Type = "auth",
      Status = new Ts6Status { Code = 0, Message = "ok" },
      Payload = new AuthResponsePayload {
        ApiKey = "top-level",
        Content = new AuthContent { ApiKey = "nested" },
      },
    };
    Assert.Equal("auth", authResponse.Type);
    Assert.Equal("top-level", authResponse.Payload.GetApiKey());

    var nestedOnly = new AuthResponsePayload {
      ApiKey = "",
      Content = new AuthContent { ApiKey = "nested-key" },
    };
    Assert.Equal("nested-key", nestedOnly.GetApiKey());

    var emptyPayload = new AuthResponsePayload {
      ApiKey = null,
      Content = null,
    };
    Assert.Null(emptyPayload.GetApiKey());
  }

  [Fact]
  public void Ts6ConfigDefaultsOverridesBoundsAndMetadataFallbacksWork() {
    var defaults = Ts6Config.Parse(null);
    Assert.Equal("127.0.0.1", defaults.Host);
    Assert.Equal(5899, defaults.Port);
    Assert.Equal("dev.switchboard.ts6", defaults.AppIdentifier);
    Assert.Equal("Switchboard TS6 Plugin", defaults.AppName);
    Assert.Equal("0.1.0", defaults.AppVersion);
    Assert.Equal("TeamSpeak 6 Remote Apps plugin for Switchboard", defaults.AppDescription);
    Assert.Equal(1000, defaults.ReconnectInitialDelayMs);
    Assert.Equal(10000, defaults.ReconnectMaxDelayMs);

    using var arrayDoc = JsonDocument.Parse("[1, 2]");
    var fromNonObject = Ts6Config.Parse(arrayDoc.RootElement);
    Assert.Equal(5899, fromNonObject.Port);

    using var overriddenDoc = JsonDocument.Parse("""
      {
        "HOST": "127.0.0.2",
        "PORT": 6000,
        "appIdentifier": "custom.id",
        "appName": "Custom Name",
        "appVersion": "2.3.4",
        "appDescription": "Custom Description",
        "reconnectInitialDelayMs": 250,
        "reconnectMaxDelayMs": 500
      }
      """);
    var overridden = Ts6Config.Parse(overriddenDoc.RootElement);
    Assert.Equal("127.0.0.2", overridden.Host);
    Assert.Equal(6000, overridden.Port);
    Assert.Equal("custom.id", overridden.AppIdentifier);
    Assert.Equal("Custom Name", overridden.AppName);
    Assert.Equal("2.3.4", overridden.AppVersion);
    Assert.Equal("Custom Description", overridden.AppDescription);
    Assert.Equal(250, overridden.ReconnectInitialDelayMs);
    Assert.Equal(500, overridden.ReconnectMaxDelayMs);

    // Invalid / out-of-range values fall back safely.
    using var invalidDoc = JsonDocument.Parse("""
      {
        "host": "   ",
        "port": 0,
        "appName": 123,
        "reconnectInitialDelayMs": 0,
        "reconnectMaxDelayMs": 100
      }
      """);
    var invalidLow = Ts6Config.Parse(invalidDoc.RootElement);
    Assert.Equal("127.0.0.1", invalidLow.Host);
    Assert.Equal(5899, invalidLow.Port);
    Assert.Equal(1000, invalidLow.ReconnectInitialDelayMs);
    Assert.Equal(1000, invalidLow.ReconnectMaxDelayMs);

    using var highPortDoc = JsonDocument.Parse("""
      {
        "port": 70000,
        "reconnectInitialDelayMs": 999999999999,
        "reconnectMaxDelayMs": "not-a-number"
      }
      """);
    var invalidHigh = Ts6Config.Parse(highPortDoc.RootElement);
    Assert.Equal(5899, invalidHigh.Port);
    Assert.Equal(1000, invalidHigh.ReconnectInitialDelayMs);
    Assert.Equal(10000, invalidHigh.ReconnectMaxDelayMs);

    // Metadata fallback helpers.
    Assert.Equal(
        "My Title",
        Ts6Config.ResolveAssemblyTitle(
            new AssemblyTitleAttribute("My Title"),
            new AssemblyProductAttribute("My Product")));
    Assert.Equal(
        "My Product",
        Ts6Config.ResolveAssemblyTitle(
            new AssemblyTitleAttribute("   "),
            new AssemblyProductAttribute("My Product")));
    Assert.Equal(
        "Switchboard TS6 Plugin",
        Ts6Config.ResolveAssemblyTitle(null, null));
    Assert.Equal(
        "Switchboard TS6 Plugin",
        Ts6Config.ResolveAssemblyTitle(null, new AssemblyProductAttribute("  ")));

    Assert.Equal(
        "1.2.3",
        Ts6Config.ResolveAssemblyVersion(
            new AssemblyInformationalVersionAttribute("1.2.3+sha123"),
            new Version(9, 9, 9)));
    Assert.Equal(
        "4.5.6",
        Ts6Config.ResolveAssemblyVersion(
            new AssemblyInformationalVersionAttribute("+shaonly"),
            new Version(4, 5, 6, 7)));
    Assert.Equal(
        "4.5.6",
        Ts6Config.ResolveAssemblyVersion(
            new AssemblyInformationalVersionAttribute("   "),
            new Version(4, 5, 6, 7)));
    Assert.Equal(
        "0.1.0",
        Ts6Config.ResolveAssemblyVersion(null, null));

    Assert.Equal(
        "Custom Desc",
        Ts6Config.ResolveAssemblyDescription(new AssemblyDescriptionAttribute("Custom Desc")));
    Assert.Equal(
        "TeamSpeak 6 Remote Apps plugin for Switchboard",
        Ts6Config.ResolveAssemblyDescription(new AssemblyDescriptionAttribute("  ")));
    Assert.Equal(
        "TeamSpeak 6 Remote Apps plugin for Switchboard",
        Ts6Config.ResolveAssemblyDescription(null));
  }

  [Fact]
  public async Task ExecuteAsyncHandlesUninitializedDisposedAndInvalidParameters() {
    using var temp = new TempDirectoryScope("ts6-invalid");
    var fakeClient = new FakeTs6Client();
    var logger = new CapturingLogger();

    // Dispose before InitializeAsync is safe.
    await using (var uninitPlugin = new Ts6Plugin((_, _, _) => fakeClient)) {
      await uninitPlugin.ExecuteAsync(
          ButtonInvocation("b0", "button", TriggerPhase.Pressed, new { button = "ptt" }),
          CancellationToken.None);
      Assert.Empty(fakeClient.SentPresses);
    }

    var plugin = new Ts6Plugin((_, _, _) => fakeClient);
    await plugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);
    Assert.True(fakeClient.Started);

    // Missing / non-object / wrong-type / blank button.
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "b-null",
            "button",
            TriggerPhase.Pressed,
            null,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);
    using var arrDoc = JsonDocument.Parse("[1]");
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "b-arr",
            "button",
            TriggerPhase.Pressed,
            arrDoc.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        ButtonInvocation("b-num", "button", TriggerPhase.Pressed, new { button = 42 }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        ButtonInvocation(
            "b-blank",
            "button",
            TriggerPhase.Pressed,
            new { other = "x", button = "   " }),
        CancellationToken.None);

    // Unknown actions covering every TryParseAction branch.
    foreach (string badAction in new[] { "", "  ", "0", "-1", "nope", "Button, 99" }) {
      await plugin.ExecuteAsync(
          ButtonInvocation("b-badact", badAction, TriggerPhase.Pressed, new { button = "ptt" }),
          CancellationToken.None);
    }

    // Unknown TriggerPhase for Button does nothing.
    await plugin.ExecuteAsync(
        ButtonInvocation("b-phase", "button", (TriggerPhase)99, new { button = "ptt" }),
        CancellationToken.None);

    Assert.Empty(fakeClient.SentPresses);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("missing required 'button'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Unknown TS6 action", StringComparison.Ordinal));

    await plugin.DisposeAsync();
    // Second DisposeAsync is a no-op.
    await plugin.DisposeAsync();
    Assert.True(fakeClient.Disposed);

    // ExecuteAsync after disposal is a no-op.
    await plugin.ExecuteAsync(
        ButtonInvocation("b-after", "button", TriggerPhase.Pressed, new { button = "ptt" }),
        CancellationToken.None);
    Assert.Empty(fakeClient.SentPresses);
  }

  [Fact]
  public async Task ButtonHoldTapModesAndDisposeCleanupWorkDeterministically() {
    using var temp = new TempDirectoryScope("ts6-deterministic");
    var fakeClient = new FakeTs6Client();
    var timeProvider = new ManualTimeProvider();
    var logger = new CapturingLogger();

    var plugin = new Ts6Plugin((_, _, _) => fakeClient, timeProvider);
    await plugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);

    // 1. Standard button press + release with tap: false and tap: "nonbool".
    await plugin.ExecuteAsync(
        ButtonInvocation("b1", "button", TriggerPhase.Pressed, new { button = "ptt", tap = false }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        ButtonInvocation(
            "b1",
            "button",
            TriggerPhase.Released,
            new { button = "ptt", tap = "bad" }),
        CancellationToken.None);
    Assert.Equal([("ptt", true), ("ptt", false)], fakeClient.SentPresses);

    // 2. Button with tap: true (Released is ignored; Pressed schedules timer non-blockingly).
    fakeClient.SentPresses.Clear();
    await plugin.ExecuteAsync(
        ButtonInvocation("b2", "button", TriggerPhase.Released, new { button = "m", tap = true }),
        CancellationToken.None);
    Assert.Empty(fakeClient.SentPresses);

    await plugin.ExecuteAsync(
        ButtonInvocation(
            "b2",
            "button",
            TriggerPhase.Pressed,
            new { button = "m", tap = true, durationMs = 0 }),
        CancellationToken.None);
    await timeProvider.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(1), timeProvider.RequestedDelays[0]);
    Assert.Equal([("m", true)], fakeClient.SentPresses);

    // Fire timer -> releases button.
    Assert.True(timeProvider.FireNextPending());
    await WaitUntilAsync(() => fakeClient.SentPresses.Count == 2, TimeSpan.FromSeconds(5));
    Assert.Equal([("m", true), ("m", false)], fakeClient.SentPresses);

    // 3. Action "tap" with default durationMs (missing / non-int / overflow) and Released ignored.
    fakeClient.SentPresses.Clear();
    await plugin.ExecuteAsync(
        ButtonInvocation("b3", "tap", TriggerPhase.Released, new { button = "t1" }),
        CancellationToken.None);
    Assert.Empty(fakeClient.SentPresses);

    await plugin.ExecuteAsync(
        ButtonInvocation(
            "b3",
            "tap",
            TriggerPhase.Pressed,
            new { button = "t1", durationMs = "abc" }),
        CancellationToken.None);
    await timeProvider.WaitForTimersAsync(2, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(50), timeProvider.RequestedDelays[1]);

    // Manually release "t1" before tap timer fires -> timer sees shouldRelease == false.
    await plugin.ExecuteAsync(
        ButtonInvocation("b3", "button", TriggerPhase.Released, new { button = "t1" }),
        CancellationToken.None);
    Assert.True(timeProvider.FireNextPending());
    Assert.Equal([("t1", true), ("t1", false)], fakeClient.SentPresses);

    // 4. Button with tap: true and default durationMs (overflow int).
    using var overflowDoc = JsonDocument.Parse("""
      { "button": "t2", "tap": true, "durationMs": 999999999999 }
      """);
    await plugin.ExecuteAsync(
        new ActionInvocation(
            "b4",
            "button",
            TriggerPhase.Pressed,
            overflowDoc.RootElement,
            KeyCode.F13,
            ModifierMask.None),
        CancellationToken.None);
    await timeProvider.WaitForTimersAsync(3, TimeSpan.FromSeconds(5));
    Assert.Equal(TimeSpan.FromMilliseconds(50), timeProvider.RequestedDelays[2]);

    // 5. Hold another button without releasing, then DisposeAsync must cancel pending tap
    //    (releasing "t2") AND release held button "stuck".
    await plugin.ExecuteAsync(
        ButtonInvocation("b5", "button", TriggerPhase.Pressed, new { button = "stuck" }),
        CancellationToken.None);

    await plugin.DisposeAsync();
    Assert.Contains(("t2", false), fakeClient.SentPresses);
    Assert.Contains(("stuck", false), fakeClient.SentPresses);
  }

  [Fact]
  public async Task TapHandlesSynchronousCompletionDisposalRaceAndReleaseError() {
    using var temp = new TempDirectoryScope("ts6-tap-edge");
    var logger = new CapturingLogger();

    // 1. Synchronous timer completion hits !tapTask.IsCompleted == false branch.
    var syncClient = new FakeTs6Client();
    await using (var syncPlugin = new Ts6Plugin(
        (_, _, _) => syncClient,
        new ManualTimeProvider(completeSynchronously: true))) {
      await syncPlugin.InitializeAsync(
          new PluginContext("ts6", temp.Path, temp.Path, logger),
          null,
          CancellationToken.None);
      await syncPlugin.ExecuteAsync(
          ButtonInvocation("sync-tap", "tap", TriggerPhase.Pressed, new { button = "fast" }),
          CancellationToken.None);
      Assert.Equal([("fast", true), ("fast", false)], syncClient.SentPresses);
    }

    // 2. Release error during tap logs FailedToReleaseTappedButton without crashing.
    var errClient = new FakeTs6Client {
      OnSendButtonPress = (_, state, _) => state
          ? Task.CompletedTask
          : throw new InvalidOperationException("release boom"),
    };
    var errTime = new ManualTimeProvider();
    await using (var errPlugin = new Ts6Plugin((_, _, _) => errClient, errTime)) {
      await errPlugin.InitializeAsync(
          new PluginContext("ts6", temp.Path, temp.Path, logger),
          null,
          CancellationToken.None);
      await errPlugin.ExecuteAsync(
          ButtonInvocation(
              "err-tap",
              "tap",
              TriggerPhase.Pressed,
              new { button = "boom", durationMs = 20 }),
          CancellationToken.None);
      await errTime.WaitForTimersAsync(1, TimeSpan.FromSeconds(5));
      errTime.FireAllPending();

      await WaitUntilAsync(
          () => logger.Entries.Any(
              e => e.Level == LogLevel.Error &&
                   e.Message.Contains(
                       "Failed to release TS6 tapped button",
                       StringComparison.Ordinal)),
          TimeSpan.FromSeconds(5));
    }

    // 3. Disposal racing during SendButtonPressAsync hits !_disposed == false when storing tapTask,
    //    and ExecuteTapAsync returning early when disposed before TryTrackPressedButton.
    var raceTime = new ManualTimeProvider();
    Ts6Plugin? racePlugin = null;
    var raceClient = new FakeTs6Client {
      OnSendButtonPress = async (_, state, _) => {
        if (state && racePlugin is not null) {
          await racePlugin.DisposeAsync();
        }
      },
    };
    racePlugin = new Ts6Plugin((_, _, _) => raceClient, raceTime);
    await racePlugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, logger),
        null,
        CancellationToken.None);
    await racePlugin.ExecuteAsync(
        ButtonInvocation(
            "race-tap",
            "tap",
            TriggerPhase.Pressed,
            new { button = "r", durationMs = 100 }),
        CancellationToken.None);
    Assert.True(raceClient.Disposed);
  }

  [Fact]
  public async Task EndToEndLoopbackAuthPersistenceReconnectAndButtonPressWork() {
    using var temp = new TempDirectoryScope("ts6-e2e");
    string authFile = temp.Combine("auth.json");
    await File.WriteAllTextAsync(authFile, """{"apiKey":"cached-stale-key"}""");

    int authAttempt = 0;
    await using var server = new LoopbackWebSocketServer((authMsg, _) => {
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

    var logger = new CapturingLogger();
    await using var plugin = new Ts6Plugin();
    JsonElement cfg = JsonSerializer.SerializeToElement(new {
      host = "127.0.0.1",
      port = server.Port,
      appIdentifier = "dev.switchboard.test",
      appName = "Switchboard Test",
      appVersion = "1.2.3",
      appDescription = "Test client",
      reconnectInitialDelayMs = 20,
      reconnectMaxDelayMs = 100,
    });

    await plugin.InitializeAsync(
        new PluginContext("ts6", temp.Path, temp.Path, logger),
        cfg,
        CancellationToken.None);

    // First auth uses stale key -> rejected -> immediate retry with empty key -> authenticated.
    using JsonDocument firstAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == "cached-stale-key",
        TimeSpan.FromSeconds(5));

    using JsonDocument secondAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == string.Empty,
        TimeSpan.FromSeconds(5));

    await WaitUntilAsync(
        () => File.Exists(authFile) &&
              File.ReadAllText(authFile).Contains("fresh-key-456", StringComparison.Ordinal),
        TimeSpan.FromSeconds(5));

    if (OperatingSystem.IsLinux()) {
      UnixFileMode mode = File.GetUnixFileMode(authFile);
      Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }

    // Server closes connection (covers CloseOutputAsync on ClientWebSocketAdapter) -> reconnects
    // with newly persisted key.
    await server.CloseCurrentClientAsync();

    using JsonDocument thirdAuth = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "auth" &&
               doc.RootElement.GetProperty("payload")
                   .GetProperty("content")
                   .GetProperty("apiKey")
                   .GetString() == "fresh-key-456",
        TimeSpan.FromSeconds(5));

    await WaitUntilAsync(
        () => logger.Entries.Count(
            e => e.Message.Contains("Authenticated", StringComparison.Ordinal)) >= 2,
        TimeSpan.FromSeconds(5));

    // Send a real buttonPress over loopback WebSocket and verify DisposeAsync releases it.
    await plugin.ExecuteAsync(
        ButtonInvocation("ptt", "button", TriggerPhase.Pressed, new { button = "ptt" }),
        CancellationToken.None);

    using JsonDocument pttDown = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
               doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
               "dev.switchboard.test.ptt" &&
               doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
        TimeSpan.FromSeconds(5));

    await plugin.DisposeAsync();

    using JsonDocument pttUp = await server.WaitForMessageAsync(
        doc => doc.RootElement.GetProperty("type").GetString() == "buttonPress" &&
               doc.RootElement.GetProperty("payload").GetProperty("button").GetString() ==
               "dev.switchboard.test.ptt" &&
               !doc.RootElement.GetProperty("payload").GetProperty("state").GetBoolean(),
        TimeSpan.FromSeconds(5));
  }

  [Fact]
  public void LogMessagesSkipFormattingWhenLoggerIsDisabled() {
    ILogger disabled = NullLogger.Instance;
    var uri = new Uri("ws://127.0.0.1:5899/");
    var error = new InvalidOperationException("err");
    Log.ButtonPressSendFailed(disabled, "btn", "err");
    Log.ConnectingToTs6(disabled, uri);
    Log.WebSocketConnectionError(disabled, "err");
    Log.UnexpectedClientLoopError(disabled, error);
    Log.ReconnectingInMs(disabled, 50);
    Log.Authenticated(disabled);
    Log.AuthRejected(disabled, "401", "denied");
    Log.ClearedCachedApiKey(disabled);
    Log.IgnoredInvalidJson(disabled, "bad json");
    Log.FailedToReadAuthFile(disabled, "/tmp/auth.json", "err");
    Log.FailedToPersistAuthFile(disabled, "/tmp/auth.json", "err");
    Log.FailedToRemoveAuthFile(disabled, "/tmp/auth.json", "err");
    Log.MissingButtonParameter(disabled, "b1");
    Log.UnknownAction(disabled, "bad", "b1");
    Log.FailedToReleaseTappedButton(disabled, error, "btn");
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

      await Task.Delay(10);
    }

    Assert.True(condition(), $"Condition was not met within {timeout.TotalMilliseconds} ms.");
  }
}
