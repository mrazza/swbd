using Switchboard.Abstractions;

namespace Switchboard.Core.Hotkeys;

/// <summary>
/// Parsed hotkey specification consisting of required modifiers and a trigger key.
/// </summary>
public readonly record struct HotkeySpec(ModifierMask Modifiers, KeyCode Key);
