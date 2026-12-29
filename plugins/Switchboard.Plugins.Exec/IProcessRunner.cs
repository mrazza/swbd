using System.Diagnostics;

namespace Switchboard.Plugins.Exec;

internal interface IRunningProcess : IDisposable {
  public Task WaitForExitAsync(CancellationToken cancellationToken = default);
}

internal interface IProcessRunner {
  public IRunningProcess? Start(ProcessStartInfo startInfo);
}

internal sealed class SystemProcessRunner : IProcessRunner {
  private readonly Func<ProcessStartInfo, Process?> _startProcess;

  public static SystemProcessRunner Instance { get; } = new(Process.Start);

  internal SystemProcessRunner(Func<ProcessStartInfo, Process?> startProcess) {
    _startProcess = startProcess;
  }

  public IRunningProcess? Start(ProcessStartInfo startInfo) {
    Process? process = _startProcess(startInfo);
    return process is null ? null : new SystemRunningProcess(process);
  }

  private sealed class SystemRunningProcess(Process process) : IRunningProcess {
    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        process.WaitForExitAsync(cancellationToken);

    public void Dispose() => process.Dispose();
  }
}
