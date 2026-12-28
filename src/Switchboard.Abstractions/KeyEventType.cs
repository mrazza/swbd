namespace Switchboard.Abstractions;

/// <summary>
/// Physical key or button state transition reported by an input provider.
/// </summary>
public enum KeyEventType : byte {
  /// <summary>Key or button was released.</summary>
  Release = 0,

  /// <summary>Key or button was pressed down.</summary>
  Press = 1,

  /// <summary>Key autorepeat event while held.</summary>
  Repeat = 2,
}
