namespace Switchboard.Abstractions;

/// <summary>
/// Bitmask of active keyboard modifier groups.
/// </summary>
[Flags]
public enum ModifierMask : byte {
  /// <summary>No modifiers held.</summary>
  None = 0,

  /// <summary>Left or right Control modifier.</summary>
  Ctrl = 1 << 0,

  /// <summary>Left or right Shift modifier.</summary>
  Shift = 1 << 1,

  /// <summary>Left or right Alt modifier.</summary>
  Alt = 1 << 2,

  /// <summary>Left or right Meta/Super modifier.</summary>
  Meta = 1 << 3,
}
