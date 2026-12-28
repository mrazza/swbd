using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class AuthContent {
  [JsonPropertyName("apiKey")]
  public string ApiKey { get; init; } = string.Empty;
}
