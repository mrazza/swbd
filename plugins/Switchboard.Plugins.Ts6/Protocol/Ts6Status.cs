using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class Ts6Status {
  [JsonPropertyName("code")]
  public int? Code { get; init; }

  [JsonPropertyName("message")]
  public string? Message { get; init; }
}
