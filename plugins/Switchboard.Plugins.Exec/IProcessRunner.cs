using System.Diagnostics;

namespace Switchboard.Plugins.Exec;

/// <summary>
/// Abstraction for launching external OS processes.
/// </summary>
internal interface IProcessRunner {
  /// <summary>
  /// Starts a process using the specified start information, or returns <see langword="null"/> if
  /// no new process resource was created.
  /// </summary>
  public IRunningProcess? Start(ProcessStartInfo startInfo);
}
