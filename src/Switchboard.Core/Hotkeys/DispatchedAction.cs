using Switchboard.Abstractions;

namespace Switchboard.Core.Hotkeys;

/// <summary>
/// Pairs a resolved plugin identifier with the <see cref="ActionInvocation"/> to execute.
/// </summary>
public sealed record DispatchedAction(string PluginId, ActionInvocation Invocation);
