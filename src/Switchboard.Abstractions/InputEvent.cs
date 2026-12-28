namespace Switchboard.Abstractions;

/// <summary>
/// Platform-neutral input event emitted by an <see cref="IInputProvider"/>.
/// </summary>
public readonly record struct InputEvent(
    KeyCode Key,
    KeyEventType Type,
    string DeviceId,
    string DeviceName,
    long TimestampMicroseconds);
