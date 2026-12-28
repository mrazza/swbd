using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class ButtonPressPayload {
  [JsonPropertyName("button")]
  public string Button { get; init; } = string.Empty;

  [JsonPropertyName("state")]
  public bool State { get; init; }
}
