using System.Text.Json;
using Switchboard.Core.Config;

namespace Switchboard.Tests;

[Collection("EnvVars")]
public sealed class ConfigLoaderTests {
  [Fact]
  public void ParseSupportsJsoncCommentsTrailingCommasAndCaseInsensitivity() {
    const string jsonc = """
      {
        // Line comment
        "pluginDirectories": [
          "/opt/switchboard/plugins",
        ],
        /* Block comment */
        "Plugins": {
          "TS6": {
            "port": 5899,
          },
        },
        "bindings": [
          {
            "id": "ptt",
            "hotkey": "Mouse4",
            "trigger": "hold",
            "swallow": true,
            "plugin": "ts6",
            "action": "button",
            "params": {
              "button": "ptt",
            },
          },
          {
            "id": "rel",
            "hotkey": "F14",
            "trigger": "release",
            "plugin": "exec",
            "action": "run",
          },
        ],
      }
      """;

    SwitchboardConfig config = ConfigLoader.Parse(jsonc);

    Assert.Single(config.PluginDirectories);
    Assert.Equal("/opt/switchboard/plugins", config.PluginDirectories[0]);
    Assert.True(config.TryGetPluginConfig("ts6", out JsonElement ts6Config));
    Assert.Equal(5899, ts6Config.GetProperty("port").GetInt32());
    Assert.True(config.HasPluginConfigured("TS6"));
    Assert.False(config.HasPluginConfigured("missing"));

    Assert.Equal(2, config.Bindings.Count);
    Assert.Equal("ptt", config.Bindings[0].Id);
    Assert.Equal("Mouse4", config.Bindings[0].Hotkey);
    Assert.Equal(TriggerMode.Hold, config.Bindings[0].Trigger);
    Assert.True(config.Bindings[0].Swallow);
    Assert.Equal("ts6", config.Bindings[0].Plugin);
    Assert.Equal("button", config.Bindings[0].Action);
    Assert.Equal(TriggerMode.Release, config.Bindings[1].Trigger);
  }

  [Fact]
  public void ParseHandlesNullSectionsAndRejectsNullRoot() {
    Assert.Throws<ArgumentNullException>(() => ConfigLoader.Parse(null!));
    Assert.Throws<JsonException>(() => ConfigLoader.Parse("null"));

    SwitchboardConfig config = ConfigLoader.Parse("""
      {
        "pluginDirectories": null,
        "plugins": null,
        "bindings": null
      }
      """);

    Assert.Empty(config.PluginDirectories);
    Assert.Empty(config.Plugins);
    Assert.Empty(config.Bindings);
  }

  [Fact]
  public void LoadFromFileParsesTempJsoncConfigCleanlyAndValidatesPath() {
    Assert.Throws<ArgumentNullException>(() => ConfigLoader.LoadFromFile(null!));
    Assert.Throws<ArgumentException>(() => ConfigLoader.LoadFromFile("   "));

    using var temp = new TempDirectoryScope("config-loader");
    string configPath = temp.Combine("config.json");
    File.WriteAllText(configPath, """
      {
        // Hermetic JSONC config
        "pluginDirectories": [],
        "plugins": {
          "ts6": { "port": 5899 },
          "exec": { "defaultShell": "/bin/sh" },
        },
        "bindings": [
          {
            "id": "ts6-push-to-talk",
            "hotkey": "Mouse4",
            "trigger": "hold",
            "swallow": true,
            "plugin": "ts6",
            "action": "button",
            "params": { "button": "ptt" },
          },
          {
            "id": "ts6-mute-toggle",
            "hotkey": "Ctrl+Shift+M",
            "trigger": "press",
            "swallow": false,
            "plugin": "ts6",
            "action": "tap",
            "params": { "button": "mute", "durationMs": 50 },
          },
          {
            "id": "notify-example",
            "hotkey": "Ctrl+Alt+F12",
            "trigger": "release",
            "plugin": "exec",
            "action": "run",
            "params": { "command": "notify-send", "args": ["Switchboard"] },
          },
        ],
      }
      """);

    SwitchboardConfig config = ConfigLoader.LoadFromFile(configPath);
    ValidationResult result = ConfigValidator.Validate(
        config,
        new HashSet<string>(["ts6", "exec"], StringComparer.OrdinalIgnoreCase));

    Assert.True(result.IsValid, string.Join("; ", result.Errors));
    Assert.Empty(result.Warnings);
    Assert.Equal(3, config.Bindings.Count);
  }

  [Fact]
  public void SwitchboardConfigTryGetPluginConfigFallsBackToCaseInsensitiveScan() {
    var config = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.Ordinal) {
        ["Other"] = JsonElement.Parse("""{"k":1}"""),
        ["TS6"] = JsonElement.Parse("""{"port":5899}"""),
      },
    };

    Assert.True(config.TryGetPluginConfig("ts6", out JsonElement found));
    Assert.Equal(5899, found.GetProperty("port").GetInt32());
    Assert.True(config.HasPluginConfigured("ts6"));
    Assert.False(config.TryGetPluginConfig("unknown", out JsonElement missing));
    Assert.Equal(default, missing);
    Assert.False(config.HasPluginConfigured("unknown"));
    Assert.Throws<ArgumentException>(() => config.TryGetPluginConfig(" ", out _));
  }

  [Fact]
  public void TriggerModeJsonConverterRoundTripsAllValuesAndHandlesObjectsAndArrays() {
    Assert.Equal("\"press\"", JsonSerializer.Serialize(TriggerMode.Press));
    Assert.Equal("\"hold\"", JsonSerializer.Serialize(TriggerMode.Hold));
    Assert.Equal("\"release\"", JsonSerializer.Serialize(TriggerMode.Release));
    Assert.Equal("\"invalid\"", JsonSerializer.Serialize(TriggerMode.Invalid));

    Assert.Equal(TriggerMode.Press, JsonSerializer.Deserialize<TriggerMode>("\"PRESS\""));
    Assert.Equal(TriggerMode.Hold, JsonSerializer.Deserialize<TriggerMode>("\"hold\""));
    Assert.Equal(TriggerMode.Release, JsonSerializer.Deserialize<TriggerMode>("\"Release\""));
    Assert.Equal(TriggerMode.Invalid, JsonSerializer.Deserialize<TriggerMode>("\"bogus\""));
    Assert.Equal(TriggerMode.Invalid, JsonSerializer.Deserialize<TriggerMode>("""{"a":1}"""));
    Assert.Equal(TriggerMode.Invalid, JsonSerializer.Deserialize<TriggerMode>("[1, 2]"));
    Assert.Equal(TriggerMode.Invalid, JsonSerializer.Deserialize<TriggerMode>("123"));
    Assert.Equal(TriggerMode.Invalid, JsonSerializer.Deserialize<TriggerMode>("null"));
  }

  [Fact]
  public void XdgPathsResolveFromEnvironmentVariablesAndFallbackToHomeHermetically() {
    using var temp = new TempDirectoryScope("xdg");
    using var seams = new CoreSeamScope();

    Dictionary<string, string?> fakeEnv = new(StringComparer.Ordinal);
    string fakeUserProfile = temp.Combine("home-profile");
    XdgPaths._getEnvironmentVariable = key => fakeEnv.GetValueOrDefault(key);
    XdgPaths._getUserProfileDirectory = () => fakeUserProfile;

    string cfgHome = temp.Combine("cfg");
    string stateHome = temp.Combine("state");
    string dataHome = temp.Combine("data");

    fakeEnv["XDG_CONFIG_HOME"] = cfgHome;
    fakeEnv["XDG_STATE_HOME"] = stateHome;
    fakeEnv["XDG_DATA_HOME"] = dataHome;

    Assert.Equal(
        Path.Combine(cfgHome, "switchboard", "config.json"),
        XdgPaths.GetConfigFilePath());
    Assert.Equal(
        Path.Combine(cfgHome, "switchboard"),
        XdgPaths.GetConfigDirectory());
    Assert.Equal(
        Path.Combine(stateHome, "switchboard"),
        XdgPaths.GetStateDirectory());
    Assert.Equal(
        Path.Combine(stateHome, "switchboard", "plugins", "ts6"),
        XdgPaths.GetPluginStateDirectory("ts6"));
    Assert.Equal(
        Path.Combine(dataHome, "switchboard", "plugins"),
        XdgPaths.GetUserPluginsDirectory());
    Assert.Equal(
        Path.Combine(AppContext.BaseDirectory, "plugins"),
        XdgPaths.GetBundledPluginsDirectory());
    Assert.Throws<ArgumentException>(() => XdgPaths.GetPluginStateDirectory(" "));

    string customPath = temp.Combine("custom", "my.json");
    Assert.Equal(Path.GetFullPath(customPath), XdgPaths.GetConfigFilePath(customPath));
    Assert.Equal(Path.GetFullPath(temp.Combine("custom")), XdgPaths.GetConfigDirectory(customPath));
    Assert.Equal(Environment.CurrentDirectory, XdgPaths.GetConfigDirectory("/"));

    // Fallback to UserProfile when XDG env vars are unset.
    fakeEnv.Clear();
    Assert.Equal(
        Path.Combine(fakeUserProfile, ".config", "switchboard", "config.json"),
        XdgPaths.GetConfigFilePath());
    Assert.Equal(
        Path.Combine(fakeUserProfile, ".local", "state", "switchboard"),
        XdgPaths.GetStateDirectory());
    Assert.Equal(
        Path.Combine(fakeUserProfile, ".local", "share", "switchboard", "plugins"),
        XdgPaths.GetUserPluginsDirectory());

    // Fallback to HOME env var when UserProfile is empty.
    fakeUserProfile = string.Empty;
    string envHome = temp.Combine("env-home");
    fakeEnv["HOME"] = envHome;
    Assert.Equal(
        Path.Combine(envHome, ".config", "switchboard", "config.json"),
        XdgPaths.GetConfigFilePath());

    // Fallback to "." when both UserProfile and HOME are empty/null.
    fakeEnv["HOME"] = null;
    Assert.Equal(
        Path.Combine(".", ".config", "switchboard", "config.json"),
        XdgPaths.GetConfigFilePath());
  }

  [Fact]
  public void XdgPathsDefaultUserProfileDelegateReturnsNonNullString() {
    using var env = new EnvironmentVariableScope();
    using var temp = new TempDirectoryScope("xdg-default");
    env.Set("XDG_CONFIG_HOME", null);
    env.Set("HOME", temp.Path);

    string resolved = XdgPaths.GetConfigFilePath();
    Assert.EndsWith(Path.Combine(".config", "switchboard", "config.json"), resolved);
  }

  [Fact]
  public void ValidateDetectsNullEntriesEmptyFieldsDuplicatesBadHotkeyTriggerAndMissingPlugin() {
    Assert.Throws<ArgumentNullException>(() => ConfigValidator.Validate(null!));

    var config = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["uninstalled"] = JsonElement.Parse("{}"),
        ["ts6"] = JsonElement.Parse("{}"),
      },
      Bindings = [
        null!,
        new BindingConfig {
          Id = "   ",
          Hotkey = "",
          Trigger = TriggerMode.Release,
          Plugin = " ",
          Action = "ok",
        },
        new BindingConfig {
          Id = "dup",
          Hotkey = "Ctrl",
          Trigger = TriggerMode.Invalid,
          Plugin = "missing-plugin",
          Action = "",
        },
        new BindingConfig {
          Id = "DUP",
          Hotkey = "Mouse4",
          Trigger = TriggerMode.Hold,
          Plugin = "ts6",
          Action = "button",
        },
      ],
    };

    ValidationResult result = ConfigValidator.Validate(
        config,
        new HashSet<string>(["ts6"], StringComparer.OrdinalIgnoreCase));

    Assert.False(result.IsValid);
    Assert.Contains(result.Errors, e => e.Contains("index 0 is null", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'id'", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'hotkey'", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'plugin'", StringComparison.Ordinal));
    Assert.Contains(
        result.Errors,
        e => e.Contains("Duplicate binding id", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("invalid hotkey", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("invalid trigger", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("unknown plugin", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'action'", StringComparison.Ordinal));
    string warning = Assert.Single(result.Warnings);
    Assert.Contains("uninstalled", warning, StringComparison.Ordinal);

    // Also validate when availablePluginIds is omitted (null).
    var validWithoutPlugins = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["any"] = JsonElement.Parse("{}"),
      },
      Bindings = [
        new BindingConfig {
          Id = "ok",
          Hotkey = "F13",
          Trigger = TriggerMode.Press,
          Plugin = "any",
          Action = "run",
        },
      ],
    };

    ValidationResult withoutSet = ConfigValidator.Validate(validWithoutPlugins);
    Assert.True(withoutSet.IsValid);
    Assert.Empty(withoutSet.Errors);
    Assert.Empty(withoutSet.Warnings);
  }

  [Fact]
  public void ParseAndValidateCollectsInvalidJsonTriggersInSinglePass() {
    const string json = """
      {
        "bindings": [
          {
            "id": "bad-string",
            "hotkey": "Ctrl",
            "trigger": "doubletap",
            "plugin": "missing",
            "action": ""
          },
          {
            "id": "bad-number",
            "hotkey": "Mouse4",
            "trigger": 1,
            "plugin": "ts6",
            "action": "button"
          },
          {
            "id": "bad-null",
            "hotkey": "Mouse5",
            "trigger": null,
            "plugin": "ts6",
            "action": "button"
          },
          {
            "id": "bad-object",
            "hotkey": "F13",
            "trigger": {"nested": true},
            "plugin": "ts6",
            "action": "button"
          },
          {
            "id": "bad-array",
            "hotkey": "F14",
            "trigger": ["hold"],
            "plugin": "ts6",
            "action": "button"
          }
        ]
      }
      """;

    SwitchboardConfig config = ConfigLoader.Parse(json);

    Assert.All(config.Bindings, b => Assert.Equal(TriggerMode.Invalid, b.Trigger));

    ValidationResult result = ConfigValidator.Validate(
        config,
        new HashSet<string>(["ts6"], StringComparer.OrdinalIgnoreCase));

    Assert.False(result.IsValid);
    Assert.Equal(
        5,
        result.Errors.Count(e => e.Contains("invalid trigger", StringComparison.Ordinal)));
    Assert.Contains(result.Errors, e => e.Contains("invalid hotkey", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("unknown plugin", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'action'", StringComparison.Ordinal));
  }
}
