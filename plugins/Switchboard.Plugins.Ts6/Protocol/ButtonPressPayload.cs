using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Payload for a TS6 Remote Apps <c>buttonPress</c> request frame.
/// </summary>
internal sealed class ButtonPressPayload {
  /// <summary>Gets the qualified virtual button identifier.</summary>
  [JsonPropertyName("button")]
  public string Button { get; init; } = string.Empty;

  /// <summary>Gets a value indicating whether the virtual button is pressed.</summary>
  [JsonPropertyName("state")]
  public bool State { get; init; }
}
