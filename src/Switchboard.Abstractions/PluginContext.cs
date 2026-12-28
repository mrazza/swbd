using Microsoft.Extensions.Logging;

namespace Switchboard.Abstractions;

/// <summary>
/// Host-provided environment paths and logger passed to a plugin during initialization.
/// </summary>
public sealed record PluginContext(
    string PluginId,
    string StateDirectory,
    string ConfigDirectory,
    ILogger Logger);
