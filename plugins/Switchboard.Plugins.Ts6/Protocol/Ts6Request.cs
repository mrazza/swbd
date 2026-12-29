using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Generic outgoing request frame sent to the TS6 Remote Apps WebSocket API.
/// </summary>
/// <typeparam name="TPayload">Type of the request payload object.</typeparam>
internal sealed class Ts6Request<TPayload> {
  /// <summary>Gets the TS6 message type discriminator.</summary>
  [JsonPropertyName("type")]
  public string Type { get; init; } = string.Empty;

  /// <summary>Gets the typed payload for the request.</summary>
  [JsonPropertyName("payload")]
  public required TPayload Payload { get; init; }
}
