using System.Text.Json;

namespace Switchboard.Abstractions;

/// <summary>
/// Contract implemented by dynamically loaded Switchboard hotkey plugins.
/// </summary>
public interface IHotkeyPlugin : IAsyncDisposable {
  /// <summary>Gets the unique plugin identifier referenced by configuration bindings.</summary>
  public string Id { get; }

  /// <summary>Gets the human-readable display name of the plugin.</summary>
  public string Name { get; }

  /// <summary>Gets the semantic version of the plugin.</summary>
  public Version Version { get; }

  /// <summary>
  /// Initializes the plugin with its runtime context and optional JSON configuration section.
  /// </summary>
  public Task InitializeAsync(
      PluginContext context,
      JsonElement? config,
      CancellationToken cancellationToken);

  /// <summary>
  /// Executes a matched hotkey binding action.
  /// </summary>
  public Task ExecuteAsync(ActionInvocation invocation, CancellationToken cancellationToken);
}
