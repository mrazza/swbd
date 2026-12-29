using System.Diagnostics;

namespace Switchboard.Plugins.Exec;

internal interface IProcessRunner {
  public IRunningProcess? Start(ProcessStartInfo startInfo);
}
