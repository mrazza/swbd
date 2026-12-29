namespace Switchboard.Core.Config;

/// <summary>
/// Resolves Switchboard configuration, state, and plugin directories using XDG conventions.
/// </summary>
public static class XdgPaths {
  private const string _appDirectoryName = "switchboard";

  internal static Func<string, string?> _getEnvironmentVariable =
      Environment.GetEnvironmentVariable;
  internal static Func<string> _getUserProfileDirectory =
      static () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

  /// <summary>
  /// Returns the resolved path to <c>config.json</c> or <paramref name="overridePath"/>.
  /// </summary>
  public static string GetConfigFilePath(string? overridePath = null) {
    if (!string.IsNullOrWhiteSpace(overridePath)) {
      return Path.GetFullPath(overridePath);
    }

    string configBase = GetXdgBaseDirectory("XDG_CONFIG_HOME", ".config");
    return Path.Combine(configBase, _appDirectoryName, "config.json");
  }

  /// <summary>
  /// Returns the directory containing the active configuration file.
  /// </summary>
  public static string GetConfigDirectory(string? overrideConfigPath = null) {
    string configPath = GetConfigFilePath(overrideConfigPath);
    return Path.GetDirectoryName(configPath) ?? Environment.CurrentDirectory;
  }

  /// <summary>
  /// Returns the Switchboard XDG state directory.
  /// </summary>
  public static string GetStateDirectory() {
    string stateBase = GetXdgBaseDirectory("XDG_STATE_HOME", ".local", "state");
    return Path.Combine(stateBase, _appDirectoryName);
  }

  /// <summary>
  /// Returns the user-scoped XDG plugins directory.
  /// </summary>
  public static string GetUserPluginsDirectory() {
    string dataBase = GetXdgBaseDirectory("XDG_DATA_HOME", ".local", "share");
    return Path.Combine(dataBase, _appDirectoryName, "plugins");
  }

  /// <summary>
  /// Returns the bundled plugins directory co-located with the daemon binary.
  /// </summary>
  public static string GetBundledPluginsDirectory() {
    return Path.Combine(AppContext.BaseDirectory, "plugins");
  }

  /// <summary>
  /// Returns the persistent state directory assigned to <paramref name="pluginId"/>.
  /// </summary>
  public static string GetPluginStateDirectory(string pluginId) {
    ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
    return Path.Combine(GetStateDirectory(), "plugins", pluginId);
  }

  private static string GetXdgBaseDirectory(string envVariable, params string[] fallbackSegments) {
    string? envValue = _getEnvironmentVariable(envVariable);
    if (!string.IsNullOrWhiteSpace(envValue)) {
      return Path.GetFullPath(envValue);
    }

    string home = _getUserProfileDirectory();
    if (string.IsNullOrWhiteSpace(home)) {
      home = _getEnvironmentVariable("HOME") ?? ".";
    }

    string[] paths = new string[fallbackSegments.Length + 1];
    paths[0] = home;
    Array.Copy(fallbackSegments, 0, paths, 1, fallbackSegments.Length);
    return Path.Combine(paths);
  }
}
