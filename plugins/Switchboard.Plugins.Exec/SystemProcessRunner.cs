using System.Diagnostics;

namespace Switchboard.Plugins.Exec;

/// <summary>
/// Default <see cref="IProcessRunner"/> implementation backed by <see cref="Process"/>.
/// </summary>
internal sealed class SystemProcessRunner : IProcessRunner {
  private sealed class SystemRunningProcess(Process process) : IRunningProcess {
    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        process.WaitForExitAsync(cancellationToken);

    public void Dispose() => process.Dispose();
  }

  /// <summary>Gets the shared singleton instance of <see cref="SystemProcessRunner"/>.</summary>
  public static SystemProcessRunner Instance { get; } = new();

  /// <inheritdoc />
  public IRunningProcess? Start(ProcessStartInfo startInfo) {
    var process = Process.Start(startInfo);
    return process is null ? null : new SystemRunningProcess(process);
  }
}
