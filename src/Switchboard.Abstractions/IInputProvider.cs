namespace Switchboard.Abstractions;

/// <summary>
/// Platform-specific provider that discovers input devices and streams global key events.
/// </summary>
public interface IInputProvider : IAsyncDisposable {
  /// <summary>
  /// Enumerates discovered input devices, including inaccessible devices when permissions are
  /// insufficient to open them.
  /// </summary>
  public IReadOnlyList<InputDeviceInfo> EnumerateDevices();

  /// <summary>
  /// Monitors input devices until cancellation and invokes <paramref name="onEvent"/> for each
  /// event, honoring swallow decisions for devices matching <paramref name="swallowRules"/>.
  /// </summary>
  public Task RunAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken);
}
