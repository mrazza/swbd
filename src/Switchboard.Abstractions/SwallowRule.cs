namespace Switchboard.Abstractions;

/// <summary>
/// Specifies a key and optional device filter for which input events may be swallowed.
/// </summary>
public readonly record struct SwallowRule(KeyCode Key, string? DeviceFilter);
