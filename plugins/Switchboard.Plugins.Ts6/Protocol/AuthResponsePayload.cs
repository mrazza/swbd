using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

internal sealed class AuthResponsePayload {
  [JsonPropertyName("apiKey")]
  public string? ApiKey { get; init; }

  [JsonPropertyName("content")]
  public AuthContent? Content { get; init; }

  public string? GetApiKey() =>
      !string.IsNullOrEmpty(ApiKey) ? ApiKey : Content?.ApiKey;
}
