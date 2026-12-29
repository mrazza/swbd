using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Response frame returned by TS6 for an <c>auth</c> request.
/// </summary>
internal sealed class AuthResponse {
  /// <summary>Gets the TS6 message type discriminator.</summary>
  [JsonPropertyName("type")]
  public string? Type { get; init; }

  /// <summary>Gets the status object reporting authentication success or failure.</summary>
  [JsonPropertyName("status")]
  public Ts6Status? Status { get; init; }

  /// <summary>Gets the authentication payload containing the issued API key.</summary>
  [JsonPropertyName("payload")]
  public AuthResponsePayload? Payload { get; init; }
}
