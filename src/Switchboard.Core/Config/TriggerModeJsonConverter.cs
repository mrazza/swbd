using System.Text.Json;
using System.Text.Json.Serialization;

namespace Switchboard.Core.Config;

/// <summary>
/// Serializes and deserializes <see cref="TriggerMode"/> values as case-insensitive JSON
/// strings, mapping unrecognized or non-string tokens to <see cref="TriggerMode.Invalid"/> so
/// configuration validation can report all errors in a single pass.
/// </summary>
internal sealed class TriggerModeJsonConverter : JsonConverter<TriggerMode> {
  /// <inheritdoc />
  public override bool HandleNull => true;

  /// <inheritdoc />
  public override TriggerMode Read(
      ref Utf8JsonReader reader,
      Type typeToConvert,
      JsonSerializerOptions options) {
    if (reader.TokenType == JsonTokenType.String) {
      string? value = reader.GetString();
      if (string.Equals(value, "press", StringComparison.OrdinalIgnoreCase)) {
        return TriggerMode.Press;
      }

      if (string.Equals(value, "hold", StringComparison.OrdinalIgnoreCase)) {
        return TriggerMode.Hold;
      }

      if (string.Equals(value, "release", StringComparison.OrdinalIgnoreCase)) {
        return TriggerMode.Release;
      }

      return TriggerMode.Invalid;
    }

    if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) {
      reader.Skip();
    }

    return TriggerMode.Invalid;
  }

  /// <inheritdoc />
  public override void Write(
      Utf8JsonWriter writer,
      TriggerMode value,
      JsonSerializerOptions options) {
    string text = value switch {
      TriggerMode.Press => "press",
      TriggerMode.Hold => "hold",
      TriggerMode.Release => "release",
      _ => "invalid",
    };
    writer.WriteStringValue(text);
  }
}
