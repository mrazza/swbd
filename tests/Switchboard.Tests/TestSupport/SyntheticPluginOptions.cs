namespace Switchboard.Tests;

internal sealed class SyntheticPluginOptions {
  public string PluginId { get; init; } = "synthetic";
  public string? PluginName { get; init; }
  public string? RecordFilePath { get; init; }
  public string? InitSignalFilePath { get; init; }
  public string? InitGateFilePath { get; init; }
  public bool ThrowOnCtor { get; init; }
  public bool ThrowOnInit { get; init; }
  public bool ThrowOperationCanceledOnInit { get; init; }
  public bool WaitForCancellationOnInit { get; init; }
  public bool ThrowOnExecute { get; init; }
  public int ExecuteDelayMs { get; init; }
  public bool ThrowOnDispose { get; init; }
  public bool IncludeNonPluginTypes { get; init; }
}
