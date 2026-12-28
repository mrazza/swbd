namespace Switchboard.Tests;

public sealed class TempDirectoryScope : IDisposable {
  public string Path { get; }

  public TempDirectoryScope(string? prefix = null) {
    string name = $"{prefix ?? "switchboard-test"}-{Guid.NewGuid():N}";
    Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name);
    Directory.CreateDirectory(Path);
  }

  public string Combine(params string[] segments) {
    string[] all = new string[segments.Length + 1];
    all[0] = Path;
    Array.Copy(segments, 0, all, 1, segments.Length);
    return System.IO.Path.Combine(all);
  }

  public void Dispose() {
    try {
      if (Directory.Exists(Path)) {
        Directory.Delete(Path, recursive: true);
      }
    } catch (IOException) {
      // Best-effort temp cleanup.
    } catch (UnauthorizedAccessException) {
      // Best-effort temp cleanup.
    }
  }
}
