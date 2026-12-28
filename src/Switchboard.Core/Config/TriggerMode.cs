using System.Text.Json.Serialization;

namespace Switchboard.Core.Config;

/// <summary>
/// Hotkey trigger behavior for a binding.
/// </summary>
[JsonConverter(typeof(TriggerModeJsonConverter))]
public enum TriggerMode : byte {
  /// <summary>Invalid or unrecognized trigger value captured for validation reporting.</summary>
  Invalid = 0,

  /// <summary>Fires once when the hotkey is pressed.</summary>
  Press = 1,

  /// <summary>Fires on both press and release while the hotkey is held.</summary>
  Hold = 2,

  /// <summary>Fires once when a previously matched hotkey is released.</summary>
  Release = 3,
}
