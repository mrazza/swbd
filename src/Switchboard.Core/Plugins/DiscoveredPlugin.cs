namespace Switchboard.Core.Plugins;

/// <summary>
/// Metadata describing a plugin assembly discovered on disk.
/// </summary>
public sealed record DiscoveredPlugin(string Id, string AssemblyPath, string TypeName);
