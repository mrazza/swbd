using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Payload of a TS6 <c>auth</c> response carrying the API key.
/// </summary>
internal sealed class AuthResponsePayload {
  /// <summary>Gets the top-level API key returned by TS6, if present.</summary>
  [JsonPropertyName("apiKey")]
  public string? ApiKey { get; init; }

  /// <summary>Gets the nested authentication content block, if present.</summary>
  [JsonPropertyName("content")]
  public AuthContent? Content { get; init; }

  /// <summary>
  /// Returns the API key from the top-level property or falls back to <see cref="Content"/>.
  /// </summary>
  public string? GetApiKey() =>
      !string.IsNullOrEmpty(ApiKey) ? ApiKey : Content?.ApiKey;
}
