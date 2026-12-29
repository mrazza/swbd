namespace Switchboard.Plugins.Exec;

/// <summary>
/// Trigger phase filter controlling when a command execution binding fires.
/// </summary>
internal enum ExecPhase : byte {
  /// <summary>Runs the command only when the hotkey is pressed.</summary>
  Pressed = 0,

  /// <summary>Runs the command only when the hotkey is released.</summary>
  Released = 1,

  /// <summary>Runs the command on both hotkey press and release events.</summary>
  Both = 2,
}
