using Switchboard.Core.Hotkeys;

namespace Switchboard.Core.Config;

/// <summary>
/// Validates parsed <see cref="SwitchboardConfig"/> bindings and plugin references.
/// </summary>
public static class ConfigValidator {
  /// <summary>
  /// Validates <paramref name="config"/> against syntax rules and optional discovered plugin IDs.
  /// </summary>
  public static ValidationResult Validate(
      SwitchboardConfig config,
      IReadOnlySet<string>? availablePluginIds = null) {
    ArgumentNullException.ThrowIfNull(config);

    List<string> errors = [];
    List<string> warnings = [];
    HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);

    HashSet<string>? normalizedAvailablePlugins = availablePluginIds is not null
        ? new HashSet<string>(availablePluginIds, StringComparer.OrdinalIgnoreCase)
        : null;

    for (int i = 0; i < config.Bindings.Count; i++) {
      BindingConfig? binding = config.Bindings[i];
      if (binding is null) {
        errors.Add($"Binding at index {i} is null.");
        continue;
      }

      string label = string.IsNullOrWhiteSpace(binding.Id)
          ? $"at index {i}"
          : $"'{binding.Id}'";

      if (string.IsNullOrWhiteSpace(binding.Id)) {
        errors.Add($"Binding {label} must have a non-empty 'id'.");
      } else if (!seenIds.Add(binding.Id)) {
        errors.Add($"Duplicate binding id '{binding.Id}'.");
      }

      if (string.IsNullOrWhiteSpace(binding.Hotkey)) {
        errors.Add($"Binding {label} must have a non-empty 'hotkey'.");
      } else if (!HotkeyParser.TryParse(binding.Hotkey, out _, out string? hotkeyError)) {
        errors.Add($"Binding {label} has invalid hotkey '{binding.Hotkey}': {hotkeyError}");
      }

      if (binding.Trigger is not (TriggerMode.Hold or TriggerMode.Press or TriggerMode.Release)) {
        errors.Add(
            $"Binding {label} has invalid trigger '{binding.Trigger}'. " +
            "Expected 'hold', 'press', or 'release'.");
      }

      if (string.IsNullOrWhiteSpace(binding.Plugin)) {
        errors.Add($"Binding {label} must have a non-empty 'plugin'.");
      } else if (normalizedAvailablePlugins is not null &&
                 !normalizedAvailablePlugins.Contains(binding.Plugin)) {
        errors.Add($"Binding {label} references unknown plugin '{binding.Plugin}'.");
      }

      if (string.IsNullOrWhiteSpace(binding.Action)) {
        errors.Add($"Binding {label} must have a non-empty 'action'.");
      }
    }

    if (normalizedAvailablePlugins is not null) {
      foreach (string pluginId in config.Plugins.Keys) {
        if (!normalizedAvailablePlugins.Contains(pluginId)) {
          warnings.Add(
              $"Configured plugin '{pluginId}' was not found in available plugin directories.");
        }
      }
    }

    return new ValidationResult(errors.Count == 0, errors, warnings);
  }
}
