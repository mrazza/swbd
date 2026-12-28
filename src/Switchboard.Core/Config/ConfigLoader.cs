using System.Text.Json;

namespace Switchboard.Core.Config;

/// <summary>
/// Loads and parses JSONC Switchboard configuration files.
/// </summary>
public static class ConfigLoader {
  private static readonly JsonSerializerOptions _jsonOptions = new() {
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    PropertyNameCaseInsensitive = true,
  };

  /// <summary>
  /// Reads and parses a configuration file from <paramref name="path"/>.
  /// </summary>
  public static SwitchboardConfig LoadFromFile(string path) {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    string json = File.ReadAllText(path);
    return Parse(json);
  }

  /// <summary>
  /// Deserializes a JSONC configuration string into a normalized <see cref="SwitchboardConfig"/>.
  /// </summary>
  public static SwitchboardConfig Parse(string json) {
    ArgumentNullException.ThrowIfNull(json);

    SwitchboardConfig config = JsonSerializer.Deserialize<SwitchboardConfig>(json, _jsonOptions)
        ?? throw new JsonException("Configuration JSON deserialized to null.");

    config.PluginDirectories ??= [];
    config.Bindings ??= [];

    Dictionary<string, JsonElement> normalizedPlugins = new(StringComparer.OrdinalIgnoreCase);
    if (config.Plugins is not null) {
      foreach (KeyValuePair<string, JsonElement> entry in config.Plugins) {
        normalizedPlugins[entry.Key] = entry.Value;
      }
    }

    config.Plugins = normalizedPlugins;
    return config;
  }
}
