using System.Text.Json;

namespace Switchboard.Core.Config;

/// <summary>
/// Configuration entry binding a hotkey expression to a plugin action.
/// </summary>
public sealed class BindingConfig {
  /// <summary>Gets or sets the unique binding identifier.</summary>
  public string Id { get; set; } = string.Empty;

  /// <summary>
  /// Gets or sets the hotkey expression (e.g., <c>Mouse4</c> or <c>Ctrl+Shift+M</c>).
  /// </summary>
  public string Hotkey { get; set; } = string.Empty;

  /// <summary>
  /// Gets or sets the trigger mode (<see cref="TriggerMode.Hold"/>,
  /// <see cref="TriggerMode.Press"/>, or <see cref="TriggerMode.Release"/>).
  /// </summary>
  public TriggerMode Trigger { get; set; } = TriggerMode.Press;

  /// <summary>Gets or sets whether matched key events are swallowed via uinput mirroring.</summary>
  public bool Swallow { get; set; }

  /// <summary>Gets or sets an optional device path or name substring filter.</summary>
  public string? Device { get; set; }

  /// <summary>Gets or sets the target plugin identifier.</summary>
  public string Plugin { get; set; } = string.Empty;

  /// <summary>Gets or sets the plugin action name to invoke.</summary>
  public string Action { get; set; } = string.Empty;

  /// <summary>Gets or sets optional action-specific JSON parameters.</summary>
  public JsonElement? Params { get; set; }
}
