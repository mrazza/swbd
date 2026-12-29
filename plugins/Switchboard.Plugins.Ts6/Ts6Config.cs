using System.Reflection;
using System.Text.Json;

namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Configuration settings for the TeamSpeak 6 Remote Apps plugin.
/// </summary>
public sealed class Ts6Config {
  private const string _defaultHost = "127.0.0.1";
  private const int _defaultPort = 5899;
  private const string _defaultAppIdentifier = "dev.switchboard.ts6";
  private const int _defaultReconnectInitialDelayMs = 1000;
  private const int _defaultReconnectMaxDelayMs = 10000;

  private static readonly string _defaultAppName = ResolveAssemblyTitle(
      typeof(Ts6Config).Assembly.GetCustomAttribute<AssemblyTitleAttribute>(),
      typeof(Ts6Config).Assembly.GetCustomAttribute<AssemblyProductAttribute>());
  private static readonly string _defaultAppVersion = ResolveAssemblyVersion(
      typeof(Ts6Config).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>(),
      typeof(Ts6Config).Assembly.GetName().Version);
  private static readonly string _defaultAppDescription = ResolveAssemblyDescription(
      typeof(Ts6Config).Assembly.GetCustomAttribute<AssemblyDescriptionAttribute>());

  /// <summary>Gets the TS6 Remote Apps WebSocket host address.</summary>
  public string Host { get; init; } = _defaultHost;

  /// <summary>Gets the TS6 Remote Apps WebSocket port.</summary>
  public int Port { get; init; } = _defaultPort;

  /// <summary>Gets the reverse-domain application identifier sent during authentication.</summary>
  public string AppIdentifier { get; init; } = _defaultAppIdentifier;

  /// <summary>Gets the display name shown in the TS6 authorization prompt.</summary>
  public string AppName { get; init; } = _defaultAppName;

  /// <summary>Gets the application version string reported to TS6.</summary>
  public string AppVersion { get; init; } = _defaultAppVersion;

  /// <summary>Gets the application description shown in the TS6 authorization prompt.</summary>
  public string AppDescription { get; init; } = _defaultAppDescription;

  /// <summary>Gets the initial reconnect backoff delay in milliseconds.</summary>
  public int ReconnectInitialDelayMs { get; init; } = _defaultReconnectInitialDelayMs;

  /// <summary>Gets the maximum reconnect backoff delay in milliseconds.</summary>
  public int ReconnectMaxDelayMs { get; init; } = _defaultReconnectMaxDelayMs;

  /// <summary>
  /// Parses a <see cref="Ts6Config"/> from an optional JSON plugin configuration object.
  /// </summary>
  public static Ts6Config Parse(JsonElement? config) {
    if (config is not { ValueKind: JsonValueKind.Object } root) {
      return new Ts6Config();
    }

    string host = GetString(root, "host") ?? _defaultHost;
    int port = GetInt32(root, "port") ?? _defaultPort;
    if (port is < 1 or > 65535) {
      port = _defaultPort;
    }

    string appIdentifier = GetString(root, "appIdentifier") ?? _defaultAppIdentifier;
    string appName = GetString(root, "appName") ?? _defaultAppName;
    string appVersion = GetString(root, "appVersion") ?? _defaultAppVersion;
    string appDescription = GetString(root, "appDescription") ?? _defaultAppDescription;

    int initialDelay = GetInt32(root, "reconnectInitialDelayMs") ?? _defaultReconnectInitialDelayMs;
    if (initialDelay < 1) {
      initialDelay = _defaultReconnectInitialDelayMs;
    }

    int maxDelay = GetInt32(root, "reconnectMaxDelayMs") ?? _defaultReconnectMaxDelayMs;
    if (maxDelay < initialDelay) {
      maxDelay = initialDelay;
    }

    return new Ts6Config {
      Host = host,
      Port = port,
      AppIdentifier = appIdentifier,
      AppName = appName,
      AppVersion = appVersion,
      AppDescription = appDescription,
      ReconnectInitialDelayMs = initialDelay,
      ReconnectMaxDelayMs = maxDelay,
    };
  }

  /// <summary>
  /// Resolves the default application name from assembly title or product metadata.
  /// </summary>
  internal static string ResolveAssemblyTitle(
      AssemblyTitleAttribute? titleAttribute,
      AssemblyProductAttribute? productAttribute) {
    string? title = titleAttribute?.Title;
    if (!string.IsNullOrWhiteSpace(title)) {
      return title;
    }

    string? product = productAttribute?.Product;
    return !string.IsNullOrWhiteSpace(product) ? product : "Switchboard TS6 Plugin";
  }

  /// <summary>
  /// Resolves the default application version from assembly informational or binary version
  /// metadata.
  /// </summary>
  internal static string ResolveAssemblyVersion(
      AssemblyInformationalVersionAttribute? informationalAttribute,
      Version? assemblyVersion) {
    string? informational = informationalAttribute?.InformationalVersion;
    if (!string.IsNullOrWhiteSpace(informational)) {
      string cleaned = informational.Split('+')[0];
      if (!string.IsNullOrWhiteSpace(cleaned)) {
        return cleaned;
      }
    }

    return assemblyVersion?.ToString(3) ?? "0.1.0";
  }

  /// <summary>
  /// Resolves the default application description from assembly metadata.
  /// </summary>
  internal static string ResolveAssemblyDescription(
      AssemblyDescriptionAttribute? descriptionAttribute) {
    string? description = descriptionAttribute?.Description;
    return !string.IsNullOrWhiteSpace(description)
        ? description
        : "TeamSpeak 6 Remote Apps plugin for Switchboard";
  }

  private static string? GetString(JsonElement obj, string propertyName) {
    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
          prop.Value.ValueKind == JsonValueKind.String) {
        string? val = prop.Value.GetString();
        return string.IsNullOrWhiteSpace(val) ? null : val;
      }
    }

    return null;
  }

  private static int? GetInt32(JsonElement obj, string propertyName) {
    foreach (JsonProperty prop in obj.EnumerateObject()) {
      if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
          prop.Value.ValueKind == JsonValueKind.Number &&
          prop.Value.TryGetInt32(out int val)) {
        return val;
      }
    }

    return null;
  }
}
