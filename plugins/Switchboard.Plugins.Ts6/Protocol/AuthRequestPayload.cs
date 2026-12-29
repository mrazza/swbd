using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Payload for a TS6 Remote Apps <c>auth</c> request frame.
/// </summary>
internal sealed class AuthRequestPayload {
  /// <summary>Gets the reverse-domain application identifier.</summary>
  [JsonPropertyName("identifier")]
  public string Identifier { get; init; } = string.Empty;

  /// <summary>Gets the application version string.</summary>
  [JsonPropertyName("version")]
  public string Version { get; init; } = string.Empty;

  /// <summary>Gets the human-readable application name.</summary>
  [JsonPropertyName("name")]
  public string Name { get; init; } = string.Empty;

  /// <summary>Gets the application description shown in TS6.</summary>
  [JsonPropertyName("description")]
  public string Description { get; init; } = string.Empty;

  /// <summary>Gets the nested authentication content holding any cached API key.</summary>
  [JsonPropertyName("content")]
  public AuthContent Content { get; init; } = new();
}
