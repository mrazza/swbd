using System.Diagnostics;

namespace Switchboard.Plugins.Exec;

internal sealed class SystemProcessRunner : IProcessRunner {
  private sealed class SystemRunningProcess(Process process) : IRunningProcess {
    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        process.WaitForExitAsync(cancellationToken);

    public void Dispose() => process.Dispose();
  }

  public static SystemProcessRunner Instance { get; } = new();

  public IRunningProcess? Start(ProcessStartInfo startInfo) {
    var process = Process.Start(startInfo);
    return process is null ? null : new SystemRunningProcess(process);
  }
}
