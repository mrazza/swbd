using System.Diagnostics.CodeAnalysis;

namespace Switchboard.Abstractions;

/// <summary>
/// Handles a physical input event and returns whether the event should be swallowed.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Delegate name InputEventHandler is fixed by contract.")]
public delegate bool InputEventHandler(in InputEvent ev);
