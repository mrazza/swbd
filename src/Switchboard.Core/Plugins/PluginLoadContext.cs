using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Switchboard.Abstractions;

namespace Switchboard.Core.Plugins;

/// <summary>
/// Collectible <see cref="AssemblyLoadContext"/> isolating a plugin's private dependencies while
/// sharing host contract assemblies (<c>Switchboard.Abstractions</c> and
/// <c>Microsoft.Extensions.Logging.Abstractions</c>).
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext {
  private static readonly HashSet<string> _sharedAssemblyNames = new(
      [
        typeof(IHotkeyPlugin).Assembly.GetName().Name!,
        typeof(ILogger).Assembly.GetName().Name!,
      ],
      StringComparer.OrdinalIgnoreCase);

  private readonly AssemblyDependencyResolver _resolver;

  /// <summary>
  /// Initializes a collectible load context rooted at <paramref name="pluginAssemblyPath"/>.
  /// </summary>
  public PluginLoadContext(string pluginAssemblyPath)
      : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath), isCollectible: true) {
    ArgumentException.ThrowIfNullOrWhiteSpace(pluginAssemblyPath);
    _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
  }

  /// <inheritdoc />
  protected override Assembly? Load(AssemblyName assemblyName) {
    if (assemblyName.Name is not null && _sharedAssemblyNames.Contains(assemblyName.Name)) {
      return null;
    }

    string? assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
    return assemblyPath is not null ? LoadFromAssemblyPath(assemblyPath) : null;
  }

  /// <inheritdoc />
  protected override nint LoadUnmanagedDll(string unmanagedDllName) {
    string? libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
    return libraryPath is not null ? LoadUnmanagedDllFromPath(libraryPath) : nint.Zero;
  }

  internal Assembly? ResolveAssembly(AssemblyName assemblyName) => Load(assemblyName);

  internal nint ResolveUnmanagedDll(string unmanagedDllName) =>
      LoadUnmanagedDll(unmanagedDllName);
}
