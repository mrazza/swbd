using System.Text.Json;

namespace Switchboard.Core.Config;

/// <summary>
/// Root Switchboard configuration model loaded from JSON.
/// </summary>
public sealed class SwitchboardConfig {
  /// <summary>Gets or sets extra directories scanned for plugin subdirectories.</summary>
  public List<string> PluginDirectories { get; set; } = [];

  /// <summary>Gets or sets per-plugin JSON configuration sections keyed by plugin ID.</summary>
  public Dictionary<string, JsonElement> Plugins { get; set; } =
      new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Gets or sets the configured hotkey bindings.</summary>
  public List<BindingConfig> Bindings { get; set; } = [];

  /// <summary>
  /// Looks up a plugin's JSON configuration section by case-insensitive plugin ID.
  /// </summary>
  public bool TryGetPluginConfig(string pluginId, out JsonElement config) {
    ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);

    if (Plugins.TryGetValue(pluginId, out config)) {
      return true;
    }

    foreach (KeyValuePair<string, JsonElement> entry in Plugins) {
      if (string.Equals(entry.Key, pluginId, StringComparison.OrdinalIgnoreCase)) {
        config = entry.Value;
        return true;
      }
    }

    config = default;
    return false;
  }

  /// <summary>
  /// Returns whether a plugin configuration section exists for <paramref name="pluginId"/>.
  /// </summary>
  public bool HasPluginConfigured(string pluginId) {
    return TryGetPluginConfig(pluginId, out _);
  }
}
