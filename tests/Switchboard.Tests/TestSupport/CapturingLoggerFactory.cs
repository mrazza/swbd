using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Switchboard.Tests;

public sealed class CapturingLoggerFactory : ILoggerFactory {
  public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } =
      new();

  public void AddProvider(ILoggerProvider provider) {
  }

  public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);

  public void Dispose() {
  }
}
