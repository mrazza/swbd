using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Minimal envelope used to inspect the <c>type</c> of an incoming TS6 JSON frame.
/// </summary>
internal sealed class Ts6MessageEnvelope {
  /// <summary>Gets the TS6 message type discriminator.</summary>
  [JsonPropertyName("type")]
  public string? Type { get; init; }
}
