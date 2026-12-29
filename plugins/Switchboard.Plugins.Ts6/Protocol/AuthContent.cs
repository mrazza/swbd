using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Authentication content block carrying the TS6 Remote Apps API key.
/// </summary>
internal sealed class AuthContent {
  /// <summary>Gets the TS6 Remote Apps API key.</summary>
  [JsonPropertyName("apiKey")]
  public string ApiKey { get; init; } = string.Empty;
}
