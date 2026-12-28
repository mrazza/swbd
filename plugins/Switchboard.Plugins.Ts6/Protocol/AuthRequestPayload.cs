using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class AuthRequestPayload {
  [JsonPropertyName("identifier")]
  public string Identifier { get; init; } = string.Empty;

  [JsonPropertyName("version")]
  public string Version { get; init; } = string.Empty;

  [JsonPropertyName("name")]
  public string Name { get; init; } = string.Empty;

  [JsonPropertyName("description")]
  public string Description { get; init; } = string.Empty;

  [JsonPropertyName("content")]
  public AuthContent Content { get; init; } = new();
}
