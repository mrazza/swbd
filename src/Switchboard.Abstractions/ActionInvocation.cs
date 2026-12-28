using System.Text.Json;

namespace Switchboard.Abstractions;

/// <summary>
/// Payload describing a triggered hotkey binding passed to a plugin.
/// </summary>
public sealed record ActionInvocation(
    string BindingId,
    string Action,
    TriggerPhase Phase,
    JsonElement? Parameters,
    KeyCode TriggerKey,
    ModifierMask ActiveModifiers);
