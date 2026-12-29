namespace Switchboard.Plugins.Exec;

/// <summary>
/// Supported actions for the command execution plugin.
/// </summary>
internal enum ExecAction : byte {
  /// <summary>Launches an external command or shell invocation.</summary>
  Run = 0,
}
