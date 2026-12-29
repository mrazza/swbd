namespace Switchboard.Plugins.Exec;

/// <summary>
/// Represents a started external process that can be awaited and disposed.
/// </summary>
internal interface IRunningProcess : IDisposable {
  /// <summary>
  /// Asynchronously waits for the underlying process to exit.
  /// </summary>
  public Task WaitForExitAsync(CancellationToken cancellationToken = default);
}
