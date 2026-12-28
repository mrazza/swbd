using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Switchboard.Plugins.Exec;

/// <summary>
/// Configuration settings for the command execution plugin.
/// </summary>
public sealed class ExecConfig {
  private const string _defaultShellPath = "/bin/sh";

  /// <summary>Gets the shell binary invoked when a binding specifies <c>shell: true</c>.</summary>
  public string DefaultShell { get; init; } = _defaultShellPath;

  /// <summary>
  /// Parses an <see cref="ExecConfig"/> from an optional JSON plugin configuration object.
  /// </summary>
  public static ExecConfig Parse(JsonElement? config, ILogger? logger = null) {
    if (config is not { ValueKind: JsonValueKind.Object } configObject) {
      return new ExecConfig();
    }

    string defaultShell = _defaultShellPath;
    if (TryGetPropertyIgnoreCase(configObject, "defaultShell", out JsonElement shellElement)) {
      if (shellElement.ValueKind == JsonValueKind.String) {
        string? configuredShell = shellElement.GetString();
        if (!string.IsNullOrWhiteSpace(configuredShell)) {
          defaultShell = configuredShell.Trim();
        } else {
          Log.EmptyDefaultShell(logger ?? NullLogger.Instance, _defaultShellPath);
        }
      } else if (shellElement.ValueKind != JsonValueKind.Null) {
        Log.NonStringDefaultShell(logger ?? NullLogger.Instance, _defaultShellPath);
      }
    }

    return new ExecConfig {
      DefaultShell = defaultShell,
    };
  }

  private static bool TryGetPropertyIgnoreCase(
      JsonElement element,
      string name,
      out JsonElement value) {
    if (element.TryGetProperty(name, out value)) {
      return true;
    }

    foreach (JsonProperty property in element.EnumerateObject()) {
      if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) {
        value = property.Value;
        return true;
      }
    }

    value = default;
    return false;
  }
}
