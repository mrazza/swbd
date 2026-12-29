using System.Text.Json.Serialization;

namespace Switchboard.Plugins.Ts6.Protocol;

/// <summary>
/// Status object returned in TS6 Remote Apps response frames.
/// </summary>
internal sealed class Ts6Status {
  /// <summary>Gets the numeric TS6 status code (<c>0</c> indicates success).</summary>
  [JsonPropertyName("code")]
  public int? Code { get; init; }

  /// <summary>Gets the optional diagnostic status message.</summary>
  [JsonPropertyName("message")]
  public string? Message { get; init; }
}
