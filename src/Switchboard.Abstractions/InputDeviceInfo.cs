namespace Switchboard.Abstractions;

/// <summary>
/// Metadata and supported key capabilities for a discovered input device.
/// </summary>
public sealed record InputDeviceInfo(
    string Id,
    string Name,
    string Path,
    bool HasKeyboardKeys,
    bool HasMouseButtons,
    IReadOnlySet<KeyCode> SupportedKeys,
    bool IsAccessible = true);
