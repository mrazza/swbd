namespace Switchboard.Plugins.Exec;

internal interface IRunningProcess : IDisposable {
  public Task WaitForExitAsync(CancellationToken cancellationToken = default);
}
