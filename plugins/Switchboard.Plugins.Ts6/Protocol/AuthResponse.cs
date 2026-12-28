using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class AuthResponse {
  [JsonPropertyName("type")]
  public string? Type { get; init; }

  [JsonPropertyName("status")]
  public Ts6Status? Status { get; init; }

  [JsonPropertyName("payload")]
  public AuthResponsePayload? Payload { get; init; }
}
