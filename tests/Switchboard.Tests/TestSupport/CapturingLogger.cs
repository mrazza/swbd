using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Switchboard.Tests;

public sealed class CapturingLogger : ILogger {
  private sealed class NullScope : IDisposable {
    public static readonly NullScope Instance = new();

    public void Dispose() {
    }
  }

  public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; }

  public CapturingLogger(
      ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)>? entries = null) {
    Entries = entries ?? new();
  }

  public IDisposable BeginScope<TState>(TState state)
      where TState : notnull => NullScope.Instance;

  public bool IsEnabled(LogLevel logLevel) => true;

  public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter) {
    Entries.Enqueue((logLevel, formatter(state, exception), exception));
  }
}
