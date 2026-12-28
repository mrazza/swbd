namespace Switchboard.Abstractions;

/// <summary>
/// Trigger phase delivered to a plugin when a hotkey binding fires.
/// </summary>
public enum TriggerPhase : byte {
  /// <summary>The bound hotkey was activated (pressed).</summary>
  Pressed = 0,

  /// <summary>The bound hotkey was deactivated (released).</summary>
  Released = 1,
}
