namespace Switchboard.Tests;

public sealed class EnvironmentVariableScope : IDisposable {
  private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

  public void Set(string name, string? value) {
    if (!_previous.ContainsKey(name)) {
      _previous[name] = Environment.GetEnvironmentVariable(name);
    }

    Environment.SetEnvironmentVariable(name, value);
  }

  public void Dispose() {
    foreach (KeyValuePair<string, string?> entry in _previous) {
      Environment.SetEnvironmentVariable(entry.Key, entry.Value);
    }
  }
}
