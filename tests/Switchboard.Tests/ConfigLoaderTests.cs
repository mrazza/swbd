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
        ],
      }
      """;

    SwitchboardConfig config = ConfigLoader.Parse(jsonc);

    Assert.Single(config.PluginDirectories);
    Assert.Equal("/opt/switchboard/plugins", config.PluginDirectories[0]);
    Assert.True(config.TryGetPluginConfig("ts6", out JsonElement ts6Config));
    Assert.Equal(5899, ts6Config.GetProperty("port").GetInt32());

    BindingConfig binding = Assert.Single(config.Bindings);
    Assert.Equal("ptt", binding.Id);
    Assert.Equal("Mouse4", binding.Hotkey);
    Assert.Equal(TriggerMode.Hold, binding.Trigger);
    Assert.True(binding.Swallow);
    Assert.Equal("ts6", binding.Plugin);
    Assert.Equal("button", binding.Action);
  }

  [Fact]
  public void LoadFromFileParsesExampleConfigCleanly() {
    string examplePath = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "docs", "config.example.json"));
    if (!File.Exists(examplePath)) {
      examplePath = Path.GetFullPath("docs/config.example.json");
    }

    SwitchboardConfig config = ConfigLoader.LoadFromFile(examplePath);
    ValidationResult result = ConfigValidator.Validate(
        config,
        new HashSet<string>(["ts6", "exec"], StringComparer.OrdinalIgnoreCase));

    Assert.True(result.IsValid, string.Join("; ", result.Errors));
    Assert.Empty(result.Warnings);
    Assert.Equal(3, config.Bindings.Count);
  }

  [Fact]
  public void XdgPathsResolveFromEnvironmentVariablesAndFallbackToHome() {
    using var temp = new TempDirectoryScope("xdg");
    using var env = new EnvironmentVariableScope();

    string cfgHome = temp.Combine("cfg");
    string stateHome = temp.Combine("state");
    string dataHome = temp.Combine("data");

    env.Set("XDG_CONFIG_HOME", cfgHome);
    env.Set("XDG_STATE_HOME", stateHome);
    env.Set("XDG_DATA_HOME", dataHome);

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

    string customPath = temp.Combine("custom", "my.json");
    Assert.Equal(Path.GetFullPath(customPath), XdgPaths.GetConfigFilePath(customPath));
    Assert.Equal(Path.GetFullPath(temp.Combine("custom")), XdgPaths.GetConfigDirectory(customPath));

    env.Set("XDG_CONFIG_HOME", null);
    env.Set("XDG_STATE_HOME", null);
    env.Set("XDG_DATA_HOME", null);

    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    Assert.Equal(
        Path.Combine(home, ".config", "switchboard", "config.json"),
        XdgPaths.GetConfigFilePath());
    Assert.Equal(
        Path.Combine(home, ".local", "state", "switchboard"),
        XdgPaths.GetStateDirectory());
    Assert.Equal(
        Path.Combine(home, ".local", "share", "switchboard", "plugins"),
        XdgPaths.GetUserPluginsDirectory());
  }

  [Fact]
  public void ValidateDetectsDuplicateIdsBadHotkeyUnknownTriggerAndMissingPlugin() {
    var config = new SwitchboardConfig {
      Plugins = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase) {
        ["uninstalled"] = JsonDocument.Parse("{}").RootElement,
      },
      Bindings = [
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
    Assert.Contains(
        result.Errors,
        e => e.Contains("Duplicate binding id", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("invalid hotkey", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("invalid trigger", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("unknown plugin", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'action'", StringComparison.Ordinal));
    Assert.Contains(result.Warnings, w => w.Contains("uninstalled", StringComparison.Ordinal));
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
          }
        ]
      }
      """;

    SwitchboardConfig config = ConfigLoader.Parse(json);

    Assert.Equal(TriggerMode.Invalid, config.Bindings[0].Trigger);
    Assert.Equal(TriggerMode.Invalid, config.Bindings[1].Trigger);
    Assert.Equal(TriggerMode.Invalid, config.Bindings[2].Trigger);

    ValidationResult result = ConfigValidator.Validate(
        config,
        new HashSet<string>(["ts6"], StringComparer.OrdinalIgnoreCase));

    Assert.False(result.IsValid);
    Assert.Equal(
        3,
        result.Errors.Count(e => e.Contains("invalid trigger", StringComparison.Ordinal)));
    Assert.Contains(result.Errors, e => e.Contains("invalid hotkey", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("unknown plugin", StringComparison.Ordinal));
    Assert.Contains(result.Errors, e => e.Contains("non-empty 'action'", StringComparison.Ordinal));
  }
}
