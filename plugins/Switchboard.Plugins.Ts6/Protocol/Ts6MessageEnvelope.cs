using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class Ts6MessageEnvelope {
  [JsonPropertyName("type")]
  public string? Type { get; init; }
}
